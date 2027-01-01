using System.Numerics;
using System.Threading;
namespace Gymnast_Tool_Suite.Core;

// A preview pass over immutable samples. Contact detection and the final
// length/collision projection live outside this pass so they can use the
// scene's actual surface transforms at each frame.
internal static class AutoCorrection
{
    internal static Dictionary<string,V>[] Solve(Model model, Part part, Dictionary<string,V>[] input,
        Dictionary<string,V>[] pins, int fps, float gravity, float strength, bool correct, bool smooth,
        bool rotate, bool secondary, HashSet<string> secondaryNodes, CancellationToken token,
        bool[]? touching = null,int firstFrame = 0)
    {
        int count = input.Length;
        var output = new Dictionary<string,V>[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            output[i] = new(input[i],input[i].Comparer);
        }
        if (count == 0 || strength <= 0 || !(correct || smooth || rotate || secondary)) return output;
        strength = Math.Clamp(strength,0,1);
        fps = Math.Max(1,fps);
        var body = part.Nodes.Where(n => n.Name is not ("Camera" or "DetectorH" or "DetectorV")
            && input[0].ContainsKey(n.Name)).ToArray();
        var marker = body.Where(n => n.Type == "CenterOfMass")
            .OrderByDescending(n => n.Name == "COM").ThenByDescending(n => n.F("NodesCount")).FirstOrDefault();
        var members = marker?.A.Where(p => p.Key.StartsWith("ChildNode",StringComparison.Ordinal))
            .Select(p => p.Value).ToHashSet();
        var masses = body.Where(n => n.Type == "Node" && n.F("Mass",1) > 0).ToArray();
        if (members != null && masses.Any(n => members.Contains(n.Name)))
            masses = masses.Where(n => members.Contains(n.Name)).ToArray();
        float total = masses.Sum(n => n.F("Mass",1));
        var weights = masses.Select(n => (n.Name, Weight: n.F("Mass",1)/total)).ToArray();
        V Center(Dictionary<string,V> pose)
        {
            V sum = default;
            foreach (var (name,weight) in weights) sum += weight*pose[name];
            return sum;
        }
        var movable = body.Where(n => n.F("Fixed") == 0).Select(n => n.Name).ToArray();
        var free = movable.Where(name => secondaryNodes.Contains(name)).ToArray();
        var center = new V[count];
        var path = new V[count];
        var support = new V[count];
        var flight = new bool[count];
        for (int i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            center[i] = path[i] = Center(input[i]);
            if (pins[i].Count == 0) continue;
            // Least-squares translation shared by all planted limbs. Any
            // remaining mismatch goes to the individual limbs, below.
            V drift = default;
            foreach (var (name,point) in pins[i])
            {
                drift += point-input[i][name];
                support[i] += point;
            }
            support[i] /= pins[i].Count;
            if (correct && i > 0 && i < count-1) path[i] += drift/pins[i].Count;
        }

        if (correct && total > 0)
        {
            // Each flight has its own takeoff/landing and duration. Selection
            // boundaries stand in for missing contacts only if the source
            // already shows a ballistic arc. Otherwise an unmarked idle or
            // walk would turn into one enormous jump.
            for (int i = 0; i < count;)
            {
                token.ThrowIfCancellationRequested();
                if (pins[i].Count != 0) { i++; continue; }
                int start = Math.Max(0,i-1);
                while (i < count && pins[i].Count == 0) i++;
                int end = Math.Min(count-1,i);
                if (end-start < 2) continue;
                // A skating or pivoting foot can be too fast to plant without
                // ever leaving the floor. Explicit launch/landing marks take priority.
                bool Marked(int index) => part.Fulcrums.GetValueOrDefault(firstFrame+index)?.ContainsValue(true)==true;
                if (touching != null && !Marked(start) && !Marked(end) &&
                    touching.AsSpan(start+1,end-start-1).IndexOf(false)<0) continue;
                float duration = (end-start)/(float)fps;
                float lift = gravity*duration*duration*.5f;
                bool clipped = pins[start].Count == 0 || pins[end].Count == 0;
                if (clipped || duration > 1.25f)
                {
                    int mid = (start+end)/2;
                    float t = (mid-start)/(float)(end-start);
                    float rise = center[mid].Y - V.Lerp(center[start],center[end],t).Y;
                    if (rise <= 0 || rise < .25f*lift*t*(1-t)) continue;
                    // Imported clips may start in the air, include unmodelled
                    // platforms, or use a different frame rate. Reject a fit
                    // that would relocate the character by a body length.
                    float radius = 0;
                    foreach (var (name,weight) in weights)
                        radius += weight*V.DistanceSquared(center[mid],input[mid][name]);
                    float limit = radius*(clipped ? .25f : 1);
                    bool plausible = true;
                    for (int j = start+1; j < end; j++)
                    {
                        t = (j-start)/(float)(end-start);
                        V fit = V.Lerp(path[start],path[end],t) + V.UnitY*(lift*t*(1-t));
                        if (V.DistanceSquared(fit,center[j]) > limit) { plausible = false; break; }
                    }
                    if (!plausible) continue;
                }
                for (int j = start+1; j < end; j++)
                {
                    float t = (j-start)/(float)(end-start);
                    path[j] = V.Lerp(path[start],path[end],t) + V.UnitY*(lift*t*(1-t));
                    flight[j] = true;
                }
            }
        }

        bool SameSupport(int a,int b) => pins[a].Count == pins[b].Count &&
            pins[a].Keys.All(pins[b].ContainsKey);
        var interior = new bool[count];
        for (int i = 1; i < count-1; i++)
            interior[i] = SameSupport(i,i-1) && SameSupport(i,i+1);
        if (smooth)
        {
            // Symmetric filtering keeps the timing of the action. Never
            // filter an impact, release, or the gravity fit itself.
            var scratch = new V[count];
            int passes = Math.Clamp((int)Math.Round(2d*fps*fps/900),1,12);
            for (int pass = 0; pass < passes; pass++)
            {
                token.ThrowIfCancellationRequested();
                Array.Copy(path,scratch,count);
                for (int i = 1; i < count-1; i++)
                {
                    if (!interior[i] || flight[i]) continue;
                    V a = scratch[i-1]-support[i-1], b = scratch[i]-support[i], c = scratch[i+1]-support[i+1];
                    V filtered = b + .25f*((a-b)+(c-b));
                    if (pins[i].Count != 0)
                    {
                        // Smooth around a planted toe, not through it. A
                        // steady pivot has constant horizontal radius, even
                        // when its supporting platform is also moving.
                        static float Radius(V p) => MathF.Sqrt(p.X*p.X+p.Z*p.Z);
                        float length = Radius(filtered);
                        if (length > 1e-4f && V.Dot(a with { Y = 0 },c with { Y = 0 }) > 0)
                        {
                            float scale = (.25f*Radius(a)+.5f*Radius(b)+.25f*Radius(c))/length;
                            filtered.X *= scale;
                            filtered.Z *= scale;
                        }
                    }
                    path[i] = support[i]+filtered;
                }
            }
        }

        for (int i = 1; i < count-1; i++)
        {
            token.ThrowIfCancellationRequested();
            var turn = Quaternion.Identity;
            if (rotate && interior[i] && total > 0)
            {
                // Difference between outgoing and incoming angular momentum,
                // in frame units, about the moving mass center. A steady spin
                // cancels, including when the orientation crosses +/-180.
                V delta = default, momentum = default;
                float xx = 0, yy = 0, zz = 0, xy = 0, xz = 0, yz = 0;
                foreach (var (name,weight) in weights)
                {
                    var r = input[i][name]-center[i];
                    var prior = input[i-1][name]-center[i-1];
                    var next = input[i+1][name]-center[i+1];
                    delta += weight*V.Cross(r,(prior-r)+(next-r));
                    momentum += .5f*weight*V.Cross(r,next-prior);
                    xx += weight*r.X*r.X; yy += weight*r.Y*r.Y; zz += weight*r.Z*r.Z;
                    xy += weight*r.X*r.Y; xz += weight*r.X*r.Z; yz += weight*r.Y*r.Z;
                }
                // Dampen poorly constrained axes on flat or linear rigs.
                float epsilon = Math.Max(.0001f,.002f*(xx+yy+zz));
                var inertia = new Matrix4x4(yy+zz+epsilon,-xy,-xz,0,
                    -xy,xx+zz+epsilon,-yz,0, -xz,-yz,xx+yy+epsilon,0, 0,0,0,1);
                if (Matrix4x4.Invert(inertia,out var inverse))
                {
                    // A planted turn can have steady angular speed but
                    // changing momentum when the rig is asymmetric. Remove
                    // that support torque rather than tilting the character.
                    if (pins[i].Count != 0)
                    {
                        V spin = V.TransformNormal(momentum,inverse);
                        float cosine = MathF.Sqrt(Math.Max(0,1-spin.LengthSquared()));
                        delta -= (2/(1+cosine))*V.Cross(spin,momentum);
                    }
                    V axis = V.TransformNormal(delta,inverse);
                    float angle = axis.Length();
                    if (angle > 1e-6f && float.IsFinite(angle))
                        turn = Quaternion.CreateFromAxisAngle(axis/angle,Math.Min(.12f,.25f*angle)*strength);
                }
            }
            V offset = strength*(path[i]-center[i]);
            foreach (string name in movable)
            {
                var p = input[i][name];
                if (turn != Quaternion.Identity) p = center[i]+V.Transform(p-center[i],turn);
                output[i][name] = p+offset;
            }
        }

        if (secondary && free.Length > 0)
        {
            // Critically damped inertial lag driven by the animated point's
            // acceleration. Use a separate state per free point. Reset on
            // contact and fade the response before the selection ends.
            const float frequency = 20;
            float dt = 1f/fps, decay = MathF.Exp(-frequency*dt);
            foreach (var name in free)
            {
                V lag = default, velocity = default;
                var last = output[0][name];
                for (int i = 1; i < count-1; i++)
                {
                    token.ThrowIfCancellationRequested();
                    V p = output[i][name], next = output[i+1][name];
                    if (pins[i].ContainsKey(name))
                        lag = velocity = default;
                    else
                    {
                        velocity -= .2f*fps*((next-p)-(p-last));
                        V step = (velocity+frequency*lag)*dt;
                        lag = (lag+step)*decay;
                        velocity = (velocity-frequency*step)*decay;
                        float fade = Math.Min(1,Math.Min(i,count-1-i)*dt*12);
                        output[i][name] += lag*(strength*fade);
                    }
                    last = p;
                }
            }
        }
        if (correct)
        {
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (flight[i] && secondary && free.Length > 0)
                {
                    V residual = V.Lerp(center[i],path[i],strength)-Center(output[i]);
                    foreach (string name in movable) output[i][name] += residual;
                }
                foreach (var (name,point) in pins[i]) output[i][name] = point;
            }
        }
        return output;
    }
}
