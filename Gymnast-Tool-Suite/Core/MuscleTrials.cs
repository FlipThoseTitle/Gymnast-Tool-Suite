using System.Numerics;

namespace Gymnast_Tool_Suite.Core;

internal sealed partial class AutomaticMuscles
{
    readonly record struct Measurements(double Stretch, double Fold, double Motion, double Jitter, double[] Strain);

    // The same physical edges and two-edge spans are measured in every run.
    // No score can improve just because a trial contains more constraints.
    List<Bundle> Optimize(List<Bundle> initial)
    {
        var baseline = Drop([]);
        if (!double.IsFinite(baseline.Stretch))
            throw new InvalidDataException("The test fall was unstable. Check node positions, lengths and masses.");
        double stability = options.Stability / 100d, rigidity = options.Rigidity / 100d;
        // Dropping half the links can improve a floor test simply by leaving
        // an entire limb unsupported. Measure support against the spread of
        // the requested layout, and scale its weight by observed deformation.
        int[] Support(List<Bundle> plan)
        {
            int[] counts = new int[nodes.Length];
            foreach (var link in plan.SelectMany(b => b.Links))
            {
                counts[link.Link.A]++;
                counts[link.Link.B]++;
            }
            return counts;
        }
        var target = Support(initial);
        int total = target.Sum();
        double weight = Math.Min(.5,baseline.Motion + baseline.Stretch + baseline.Fold) * (.5 + rigidity);
        double Cost(Measurements test, List<Bundle> plan)
        {
            var support = Support(plan);
            double missing = target.Select((n,i) => Math.Max(0,n-support[i])).Sum()/(double)total;
            double mobilityLoss = Math.Max(0,baseline.Motion-test.Motion);
            return (1+stability*2)*test.Stretch + (.25+stability)*test.Fold + .18*test.Jitter
                + (options.Mobility ? .35 + .85*(1-rigidity) : .25*(1-rigidity))*mobilityLoss
                + weight*missing + .003*(1-rigidity)*support.Sum()/nodes.Length;
        }

        var best = new List<Bundle>();
        double bestCost = Cost(baseline,[]);
        if (!double.IsFinite(bestCost)) throw new InvalidDataException("Check the rig for invalid distances.");
        var measurements = baseline;
        var visited = new HashSet<string>();
        bool Try(List<Bundle> plan)
        {
            if (plan.Count == 0) return false;
            string key = string.Join(",",plan.SelectMany(b => b.Links).Select(c => c.Link));
            if (!visited.Add(key)) return false;
            var test = Drop(plan);
            double cost = Cost(test,plan);
            if (!double.IsFinite(cost) || cost >= bestCost - 1e-9) return false;
            bestCost = cost;
            best = plan;
            measurements = test;
            return true;
        }
        Try(initial);
        double Stress(Bundle b, Measurements m) => b.Links.Average(l => m.Strain[l.Link.A] + m.Strain[l.Link.B]);
        // A bounded search swaps placement toward stressed areas, then tries
        // dropping the least useful braces. Symmetric pairs stay together.
        for (int pass = 0; pass < 3; pass++)
        {
            token.ThrowIfCancellationRequested();
            var ranked = bundles.OrderByDescending(b => Stress(b,measurements)).ThenByDescending(b => b.Priority);
            var trial = SelectBundles(ranked);
            bool improved = Try(trial);
            improved |= Try(trial.Take((trial.Count+1)/2).ToList());
            if (best.Count > 0)
            {
                var weak = best.MinBy(b => Stress(b,measurements));
                improved |= Try(best.Where(b => b != weak).ToList());
                improved |= Try(SelectBundles(best.Concat(ranked.Except(best))));
            }
            if (!improved) break;
        }
        return best;
    }

    Measurements Drop(List<Bundle> plan)
    {
        trials++;
        var scene = new SceneData { Ground = true, Gravity = 980, Fps = 60 };
        var model = scene.Models[0];
        var layer = model.Parts[0];
        var points = nodes.Select(n => new Element { Name = n.Name, A = new(n.A) }).ToArray();
        layer.Items.AddRange(points);
        layer.Items.AddRange(retained);
        layer.Items.InsertRange(points.Length + insertionIndex,MakeMuscles(plan));
        V[] rest = nodes.Select(n => n.Position).ToArray();
        V center = (rest.Aggregate(V.Min)+rest.Aggregate(V.Max))*.5f;
        var edges = retained.Where(e => e.Type == "Edge").Select(e =>
        {
            int a = ids[e["End1"]], b = ids[e["End2"]];
            return (A:a,B:b,Length:e.F("Length",V.Distance(rest[a],rest[b])));
        }).Where(e => e.Length > .0001f).ToArray();
        var spans = probes.Select(p => (p.A,p.B,Length:V.Distance(rest[p.A],rest[p.B])))
            .Where(e => e.Length > .0001f).ToArray();
        double stretch = 0, fold = 0, motion = 0, jitter = 0;
        double[] strain = new double[nodes.Length];
        var current = new V[nodes.Length];
        var previous = new V[nodes.Length];
        var velocity = new V[nodes.Length];
        float scale = edges.Length == 0 ? 1 : edges.Average(e => e.Length);
        const int ticks = 72;
        layer.Ragdoll.UnionWith(Enumerable.Range(0,ticks));
        Quaternion[] rotations = [Quaternion.Identity, Quaternion.CreateFromYawPitchRoll(.2f,.43f,1.31f),
            Quaternion.CreateFromYawPitchRoll(.8f,1.77f,-.68f)];
        foreach (var rotation in rotations)
        {
            token.ThrowIfCancellationRequested();
            float low = float.MaxValue;
            for (int i = 0; i < nodes.Length; i++)
            {
                current[i] = V.Transform(rest[i]-center,rotation);
                low = Math.Min(low,current[i].Y);
            }
            for (int i = 0; i < nodes.Length; i++)
                points[i].Position = current[i] + V.UnitY*(20-low);
            var simulation = new Simulation(model,false);
            var pose = model.Positions();
            for (int t = 0; t < ticks; t++)
            {
                token.ThrowIfCancellationRequested();
                simulation.Step(pose,t,1f/60,scene);
                for (int i = 0; i < nodes.Length; i++)
                {
                    current[i] = simulation.Display[points[i].Name];
                    if (!float.IsFinite(current[i].LengthSquared()))
                        return new(double.PositiveInfinity,0,0,0,strain);
                    V delta = current[i]-previous[i];
                    if (t >= ticks/2) jitter += (delta-velocity[i]).Length()/scale;
                    velocity[i] = delta;
                    previous[i] = current[i];
                }
                if (t < 12) continue; // 20 cm of free fall before first contact
                foreach (var e in edges)
                {
                    // A short weapon attachment can be a fraction of a
                    // centimeter. Measure its absolute error against a minimum
                    // scale so it cannot outweigh a whole limb folding.
                    double error = Math.Abs(V.Distance(current[e.A],current[e.B])-e.Length) /
                        Math.Max(e.Length,scale*.15f);
                    stretch += error;
                    strain[e.A] += error; strain[e.B] += error;
                }
                foreach (var e in spans)
                {
                    double ratio = V.Distance(current[e.A],current[e.B])/e.Length;
                    double collapse = Math.Max(0,.65-ratio) + Math.Max(0,ratio-1.35);
                    fold += collapse;
                    strain[e.A] += collapse; strain[e.B] += collapse;
                    motion += Math.Min(1,Math.Abs(1-ratio));
                }
            }
        }
        int samples = rotations.Length*(ticks-12);
        return new(stretch/(samples*Math.Max(1,edges.Length)),fold/(samples*Math.Max(1,spans.Length)),
            motion/(samples*Math.Max(1,spans.Length)),jitter/(rotations.Length*ticks/2*nodes.Length),strain);
    }
}
