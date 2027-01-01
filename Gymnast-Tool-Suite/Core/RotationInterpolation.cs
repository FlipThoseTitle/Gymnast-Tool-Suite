using System.Numerics;

namespace Gymnast_Tool_Suite.Core;

public partial class Part
{
    // Interpolate a change in orientation, with a stable choice of axis at 180°.
    static Quaternion Arc(Quaternion change, float t)
    {
        change = Quaternion.Normalize(change);
        V axis = new(change.X,change.Y,change.Z);
        float length = axis.Length();
        if (length < 1e-6f) return Quaternion.Identity;
        axis /= length;
        float angle = 2 * MathF.Atan2(length,change.W);
        int major = MathF.Abs(axis.X) > MathF.Abs(axis.Y) ? 0 : 1;
        if (MathF.Abs(axis.Z) > MathF.Abs(axis[major])) major = 2;
        if (MathF.Abs(change.W) < 1e-5f ? axis[major] < 0 : change.W < 0)
        {
            axis = -axis;
            angle = MathF.Tau-angle;
        }
        return Quaternion.CreateFromAxisAngle(axis,angle*t);
    }

    static Quaternion Swing(V a, V b)
    {
        V cross = V.Cross(a,b);
        float dot = V.Dot(a,b);
        if (cross.LengthSquared() > 1e-12f)
            return Quaternion.CreateFromAxisAngle(V.Normalize(cross),MathF.Atan2(cross.Length(),dot));
        if (dot >= 0) return Quaternion.Identity;
        V up = MathF.Abs(a.Y) < .99f ? V.UnitY : V.UnitZ;
        return new Quaternion(V.Normalize(up-a*V.Dot(a,up)),0);
    }

    static Quaternion Basis(V x,V second)
    {
        V z = V.Normalize(V.Cross(x,second));
        V y = V.Cross(z,x);
        return Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            x.X,x.Y,x.Z,0, y.X,y.Y,y.Z,0, z.X,z.Y,z.Z,0, 0,0,0,1));
    }

    // One traversal per connected rig. Use two independent links at the root
    // to capture twist, which a single bone direction cannot represent.
    void RotatePose(Pose left, Pose right, float t, Dictionary<string,V> output)
    {
        var from = left.Points;
        var to = right.Points;
        var nodes = Nodes.Where(n => n.Type == "Node" && from.ContainsKey(n.Name) && to.ContainsKey(n.Name))
            .ToDictionary(n => n.Name);
        if (nodes.Count < 2) return;
        var baseline = nodes.Keys.ToDictionary(n => n,n => output[n]);
        var graph = nodes.Keys.ToDictionary(n => n,_ => new List<string>());
        foreach (var e in Items)
        {
            if (e.Type != "Edge") continue;
            string a = e["End1"], b = e["End2"];
            if (a == b || !graph.ContainsKey(a) || !graph.ContainsKey(b)) continue;
            graph[a].Add(b);
            graph[b].Add(a);
        }

        Quaternion RootTurn(string root)
        {
            V x = default, y = default, x2 = default, y2 = default;
            float best = 1e-5f;
            foreach (string next in graph[root])
            {
                V a = from[next]-from[root], b = to[next]-to[root];
                if (a.LengthSquared()<1e-10f || b.LengthSquared()<1e-10f) continue;
                a = V.Normalize(a); b = V.Normalize(b);
                if (x == default) { x = a; x2 = b; continue; }
                float score = MathF.Min(V.Cross(x,a).LengthSquared(),V.Cross(x2,b).LengthSquared());
                if (score <= best) continue;
                best = score; y = a; y2 = b;
            }
            return y == default ? Swing(x,x2) : Quaternion.Normalize(Basis(x2,y2)*Quaternion.Conjugate(Basis(x,y)));
        }

        HashSet<string> seen = [];
        List<string> component = [];
        foreach (var root in nodes.Keys.Where(n => graph[n].Count > 0)
            .OrderByDescending(n => n == "NPivot")
            .ThenByDescending(n => nodes[n].F("Fixed") != 0)
            .ThenBy(n => nodes[n].F("Rank"))
            .ThenByDescending(n => from[n] == to[n])
            .ThenByDescending(n => graph[n].Count))
        {
            if (!seen.Add(root)) continue;
            component.Clear();
            var turn = RootTurn(root);
            Queue<(string Name, Quaternion End, Quaternion Current)> queue = new();
            queue.Enqueue((root,turn,Arc(turn,t)));
            while (queue.TryDequeue(out var parent))
            {
                component.Add(parent.Name);
                foreach (string child in graph[parent.Name])
                {
                    if (!seen.Add(child)) continue;
                    V a = from[child]-from[parent.Name], b = to[child]-to[parent.Name];
                    float la = a.Length(), lb = b.Length();
                    if (la < 1e-5f || lb < 1e-5f || nodes[child].F("Fixed") != 0)
                    {
                        queue.Enqueue((child,parent.End,parent.Current));
                        continue;
                    }
                    // Remove inherited motion before blending the child's own bend.
                    V local = V.Transform(b/lb,Quaternion.Conjugate(parent.End));
                    var swing = Swing(a/la,local);
                    var current = Quaternion.Normalize(parent.Current*Arc(swing,t));
                    V arc = V.Transform(a/la,current)*(la+(lb-la)*t);
                    // Retain the contribution of adjacent Bézier handles.
                    if (left.Curve == Interpolation.Bezier)
                        arc += baseline[child]-baseline[parent.Name]-V.Lerp(a,b,t);
                    output[child] = output[parent.Name]+arc;
                    queue.Enqueue((child,Quaternion.Normalize(parent.End*swing),current));
                }
            }
            // For an unranked rig with no pivot, keep its centroid on the
            // translation path instead of orbiting an arbitrary first endpoint.
            if (root != "NPivot" && component.All(n => nodes[n].F("Fixed") == 0 &&
                nodes[n].F("Rank") == 0 && from[n] != to[n]))
            {
                V shift = default;
                foreach (string n in component) shift += baseline[n]-output[n];
                shift /= component.Count;
                foreach (string n in component) output[n] += shift;
            }
        }
        // Closed loops can reach one joint through several paths.
        PreserveLengths(left,right,output);
        foreach (var center in Nodes.Where(n => n.Type == "CenterOfMass" && n.F("Fixed")==0))
        {
            // Carry the marker with its children, retaining authored offsets.
            if (!from.ContainsKey(center.Name) || !to.ContainsKey(center.Name)) continue;
            V delta = default;
            float mass = 0;
            foreach (var (key,name) in center.A)
            {
                if (!key.StartsWith("ChildNode",StringComparison.Ordinal) || !nodes.TryGetValue(name,out var child)) continue;
                float w = Math.Max(0,child.F("Mass",1));
                delta += (output[name]-baseline[name])*w;
                mass += w;
            }
            if (mass > 0) output[center.Name] += delta/mass;
        }
    }

    internal bool SampleCurvePreview(int frame,float blend,Dictionary<string,V> output)
    {
        int i = LeftIndex(frame);
        if (i < 0 || i+1 >= Keys.Count || Keys.Values[i].RecoveredCurve ||
            Keys.Values[i].Curve is not (Interpolation.Linear or Interpolation.Bezier) ||
            Keys.Keys[i+1]-Keys.Keys[i] <= 1 ||
            Samples.ContainsKey(frame) || Samples.ContainsKey(frame+1)) return false;
        Sample(frame,output,null,blend);
        return true;
    }
}
