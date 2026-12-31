namespace Gymnast_Tool_Suite.Core;

internal sealed partial class AutomaticMuscles
{
    readonly HashSet<int> reinforced = [];
    readonly HashSet<Pair> probes = [];

    void FindCandidates()
    {
        // A triangle is rigid, but neighboring triangles sharing just an edge
        // may still hinge in 3D. Never collapse those into one rigid body.
        var all = nodes.Select(_ => new HashSet<int>()).ToArray();
        foreach (var (a,b) in occupied) { all[a].Add(b); all[b].Add(a); }
        foreach (var (a,b) in occupied)
        {
            token.ThrowIfCancellationRequested();
            var smaller = all[a].Count <= all[b].Count ? all[a] : all[b];
            foreach (int c in smaller)
                if (c > b && all[a].Contains(c) && all[b].Contains(c))
                {
                    clusters++;
                    reinforced.Add(a); reinforced.Add(b); reinforced.Add(c);
                }
        }

        int reach = options.Structure == RigStructure.FlexibleChain ? 3 : options.Stability >= 75 ? 5 : 4;
        var seen = new int[nodes.Length];
        var rest = nodes.Select(n => n.Position).ToArray();
        var lengths = new Dictionary<Pair,float>();
        foreach (var edge in retained.Where(e => e.Type == "Edge"))
        {
            int a = ids[edge["End1"]], b = ids[edge["End2"]];
            lengths[Pair.Of(a,b)] = edge.F("Length",V.Distance(rest[a],rest[b]));
        }
        for (int i = 0; i < nodes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (component[i] < 0) continue;
            int stamp = i + 1;
            seen[i] = stamp;
            Queue<(int Node, int Previous, int Hops, bool Hub, double Length)> queue = new();
            queue.Enqueue((i,-1,0,false,0));
            bool humanoid = component[i] == body;
            int maxHops = humanoid && options.Structure != RigStructure.FlexibleChain ? 6 : reach;
            while (queue.TryDequeue(out var step))
            {
                token.ThrowIfCancellationRequested();
                branchesAt.TryGetValue(step.Node,out var groups);
                bool protect = step.Hops > 0 && groups != null && !humanoid &&
                    (options.Mobility || options.Structure == RigStructure.FlexibleChain);
                if (protect && groups!.Count > 64 && !groups.ContainsValue(-1)) continue;
                foreach (int j in graph[step.Node])
                {
                    if (seen[j] == stamp) continue;
                    bool crossing = step.Hops > 0 && groups != null && groups[step.Previous] != groups[j];
                    if (protect && crossing && groups![step.Previous] >= 0 && groups[j] >= 0) continue;
                    bool hub = step.Hub || crossing;
                    seen[j] = stamp;
                    int hops = step.Hops + 1;
                    double path = step.Length + lengths[Pair.Of(step.Node,j)];
                    if (hops < maxHops) queue.Enqueue((j,step.Node,hops,hub,path));
                    if (i >= j || hops < 2) continue;
                    var pair = new Pair(i,j);
                    float distance = V.Distance(rest[i],rest[j]);
                    if (distance < .0001f || !float.IsFinite(distance)) continue;
                    if (hops == 2 || bodyPattern.ContainsKey(pair)) probes.Add(pair);
                    if (probes.Count + candidates.Count > 60000)
                        throw new InvalidDataException("Too many nearby links. Select a smaller section of the model.");
                    if (humanoid && !bodyPattern.ContainsKey(pair)) continue;
                    if (occupied.Contains(pair) || nodes[i].F("Fixed") != 0 && nodes[j].F("Fixed") != 0) continue;
                    // A third side fixes the angle at an elbow or knee. Avoid
                    // that constraint and avoid tying limbs across a junction.
                    // A fully extended span would freeze every intervening bend,
                    // even on a chain that has spare degrees of freedom.
                    if (options.Mobility && (distance >= .995 * path ||
                        hops == 2 && graph[step.Node].Count == 2)) continue;
                    bool terminal = graph[i].Count == 1 || graph[j].Count == 1;
                    double priority = 10 - hops + (terminal ? -.6 : .3) + (hub ? -1 : 0)
                        + (options.Stability / 100d) * (hops - 2) * .85;
                    if (humanoid)
                    {
                        // Stability shifts the preference from local braces to
                        // longer whole-body supports without an abrupt cutoff.
                        priority = 10 + (options.Stability-65)/50d*(hops-2);
                    }
                    if (reinforced.Contains(i) && reinforced.Contains(j)) priority -= .7;
                    candidates.Add(pair,new(pair,hops,distance,priority));
                }
            }
        }

        HashSet<Pair> used = [];
        foreach (var (pair,candidate) in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (!used.Add(pair)) continue;
            var opposite = Pair.Of(mirror[pair.A],mirror[pair.B]);
            if (opposite != pair && candidates.TryGetValue(opposite,out var other) && used.Add(opposite))
                bundles.Add(new([candidate,other], (candidate.Priority + other.Priority)/2));
            else if (opposite == pair || occupied.Contains(opposite) || !options.Symmetry)
                bundles.Add(new([candidate],candidate.Priority));
        }
        bundles.Sort((a,b) =>
        {
            int result = b.Priority.CompareTo(a.Priority);
            return result != 0 ? result : (a.Links[0].Link.A,a.Links[0].Link.B).CompareTo((b.Links[0].Link.A,b.Links[0].Link.B));
        });
    }

    // Incremental rigidity matrix. A distance constraint contributes a row
    // with opposite endpoint gradients. Generic coordinates avoid a straight
    // rest pose masquerading as a redundant connection. Fixed DOFs are absent.
    sealed class Basis(Element[] nodes, System.Threading.CancellationToken token)
    {
        readonly Dictionary<int,Dictionary<int,double>> rows = [];
        readonly Stack<int> pivots = [];
        readonly Random random = new(7103);
        readonly Dictionary<int,double[]> coordinates = [];
        public int Rank => pivots.Count;

        double[] Point(int i) => coordinates.TryGetValue(i, out var p) ? p :
            coordinates[i] = [random.NextDouble(),random.NextDouble(),random.NextDouble()];

        public bool Add(Pair pair)
        {
            var (a,b) = pair;
            var p = Point(a); var q = Point(b);
            Dictionary<int,double> row = [];
            for (int k = 0; k < 3; k++)
            {
                if (nodes[a].F("Fixed") == 0) row[3*a+k] = p[k]-q[k];
                if (nodes[b].F("Fixed") == 0) row[3*b+k] = q[k]-p[k];
            }
            while (row.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                int col = row.Keys.Min();
                double factor = row[col];
                row.Remove(col);
                if (Math.Abs(factor) < 1e-9) continue;
                if (rows.TryGetValue(col, out var existing))
                {
                    foreach (var (key,value) in existing)
                        row[key] = row.GetValueOrDefault(key) - factor * value;
                    continue;
                }
                foreach (var key in row.Keys) row[key] /= factor;
                rows.Add(col,row);
                pivots.Push(col);
                return true;
            }
            return false;
        }
        public void Restore(int rank)
        {
            while (Rank > rank) rows.Remove(pivots.Pop());
        }
    }

    // Allocate the first braces across the whole body before concentrating
    // more links at high-degree anchors such as the neck or pelvis.
    IEnumerable<Bundle> Distribute(IEnumerable<Bundle> order)
    {
        int[] uses = new int[nodes.Length];
        foreach (var pair in bodyPattern.Keys.Where(occupied.Contains))
        {
            uses[pair.A]++;
            uses[pair.B]++;
        }
        var ordered = order.ToList();
        var pending = ordered.Where(b => bodyPattern.ContainsKey(b.Links[0].Link)).ToList();
        while (pending.Count > 0)
        {
            var bundle = pending.MinBy(b => b.Links.Average(c => Math.Min(uses[c.Link.A],uses[c.Link.B])*4 +
                Math.Max(uses[c.Link.A],uses[c.Link.B])))!;
            pending.Remove(bundle);
            foreach (var link in bundle.Links) { uses[link.Link.A]++; uses[link.Link.B]++; }
            yield return bundle;
        }
        foreach (var bundle in ordered)
            if (!bodyPattern.ContainsKey(bundle.Links[0].Link)) yield return bundle;
    }

    List<Bundle> SelectBundles(IEnumerable<Bundle> order)
    {
        List<Bundle> chosen = [];
        if (options.Rigidity == 0 || bundles.Count == 0) return chosen;
        var basis = new Basis(nodes,token);
        int[] free = new int[components.Count], budget = new int[components.Count], degree = new int[nodes.Length];
        foreach (var pair in occupied)
        {
            int c = component[pair.A];
            if (c == component[pair.B] && c >= 0 && basis.Add(pair)) free[c]--;
            if (!graph[pair.A].Contains(pair.B)) { degree[pair.A]++; degree[pair.B]++; }
        }
        double r = options.Rigidity / 100d;
        double fraction = options.Structure switch
        {
            RigStructure.FlexibleChain => .32*r, RigStructure.Frame => r, _ => .65*r*(2-r)
        };
        for (int c = 0; c < components.Count; c++)
        {
            var group = components[c];
            int fixedCount = group.Count(i => nodes[i].F("Fixed") != 0);
            int rigidMotion = fixedCount switch { 0 => 6, 1 => 3, 2 => 1, _ => 0 };
            free[c] += 3*(group.Count-fixedCount) - rigidMotion;
            int reserve = options.Mobility ? Math.Max(1,group.Count(i => graph[i].Count == 2)/2) : 0;
            budget[c] = Math.Max(0, Math.Min(free[c]-reserve, (int)Math.Ceiling(free[c]*fraction)));
        }
        if (body >= 0)
        {
            // The original solver performs a single pass. Some authored links
            // reinforce an existing distance and are not independent bars.
            // Only allow this for the verified pattern, with a mobility reserve.
            double share = options.Structure switch
            {
                RigStructure.FlexibleChain => r * .45,
                RigStructure.Frame => Math.Min(1, r*1.6),
                _ => r*(2-r)
            };
            budget[body] = Math.Max(0,(int)Math.Ceiling(bodyPattern.Count*share)-bodyPattern.Keys.Count(occupied.Contains));
            if (options.Mobility) free[body] -= Math.Max(1, components[body].Count/5);
        }
        int limit = options.Structure == RigStructure.Frame ? 6 : 1 + options.Rigidity / 35;
        foreach (var bundle in body < 0 ? order : Distribute(order))
        {
            token.ThrowIfCancellationRequested();
            int rank = basis.Rank;
            bool fits = true;
            int remaining = body < 0 ? 0 : free[body];
            foreach (var candidate in bundle.Links)
            {
                var (a,b) = candidate.Link;
                int group = component[a];
                if (--budget[group] < 0) fits = false;
                else if (group == body)
                {
                    if (basis.Add(candidate.Link) && --free[body] < 0) fits = false;
                }
                else if (degree[a] >= limit || degree[b] >= limit || !basis.Add(candidate.Link)) fits = false;
                degree[a]++; degree[b]++;
            }
            if (fits) chosen.Add(bundle);
            else
            {
                basis.Restore(rank);
                if (body >= 0) free[body] = remaining;
                foreach (var candidate in bundle.Links)
                {
                    var (a,b) = candidate.Link;
                    budget[component[a]]++; degree[a]--; degree[b]--;
                }
            }
        }
        return chosen;
    }
}
