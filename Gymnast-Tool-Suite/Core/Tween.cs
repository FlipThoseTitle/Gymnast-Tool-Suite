using System.Numerics;
namespace Gymnast_Tool_Suite.Core;

internal enum TweenMethod { Neighbors, Smooth, Inertial }

public partial class Part
{
    internal (int Left,int Right) TweenNeighbors(int frame)
    {
        int i = LeftIndex(frame);
        return (i >= 0 && Keys.Keys[i] == frame ? i-1 : i,i+1);
    }

    internal string? TweenRoot()
    {
        var names = Nodes.Select(n => n.Name).ToHashSet();
        return new[] { "NPivot", "Root", "root", "Hips", "Pelvis" }.FirstOrDefault(names.Contains)
            ?? Nodes.FirstOrDefault(n => n.Type == "CenterOfMass")?.Name;
    }

    // Bring the reference pose into the current root's position and facing.
    // With no forward marker the root still provides a translation reference.
    static Dictionary<string,V> InRootSpace(Dictionary<string,V> pose,Dictionary<string,V> current,string root)
    {
        var origin = pose[root];
        var pivot = current[root];
        V Facing(Dictionary<string,V> p)
        {
            V v = p.TryGetValue("NPelvisF",out var front) ? front-p[root] :
                p.TryGetValue("NHip_1",out var a) && p.TryGetValue("NHip_2",out var b) ? V.Cross(a-b,V.UnitY) : default;
            v.Y = 0;
            return v;
        }
        V from = Facing(pose), to = Facing(current);
        var rotation = from.LengthSquared() < 1e-8f || to.LengthSquared() < 1e-8f ? Quaternion.Identity :
            Quaternion.CreateFromAxisAngle(V.UnitY,MathF.Atan2(V.Cross(from,to).Y,V.Dot(from,to)));
        return pose.ToDictionary(p => p.Key,p => pivot+V.Transform(p.Value-origin,rotation));
    }

    internal Dictionary<string,V> Tween(int frame,Dictionary<string,V> current,Func<int,Dictionary<string,V>> sample,
        TweenMethod method,float amount,string? root)
    {
        if (amount == 0) return current;
        var (l,r) = TweenNeighbors(frame);
        if (l < 0 || r >= Keys.Count) return current;
        int left = Keys.Keys[l], right = Keys.Keys[r];
        Dictionary<string,V> Reference(int f)
        {
            var pose = sample(f);
            return root == null ? pose : InRootSpace(pose,current,root);
        }
        Dictionary<string,V> Blend(Dictionary<string,V> a, Dictionary<string,V> b,float t)
        {
            if (t == 0) return a;
            if (t == 1) return b;
            var result = a.ToDictionary(p => p.Key,p => V.Lerp(p.Value,b[p.Key],t));
            RotatePose(new Pose { Points = a, Curve = Interpolation.Linear },new Pose { Points = b },t,result);
            return result;
        }

        float weight = Math.Abs(amount);
        if (method == TweenMethod.Inertial)
        {
            // Continue the incoming velocity, or reverse the outgoing one,
            // by at most one frame. Use angular motion for articulated links.
            return Blend(Reference(amount > 0 ? frame-1 : frame+1),current,1+weight);
        }

        var target = method == TweenMethod.Neighbors ? Reference(amount < 0 ? left : right) :
            amount < 0 ? Blend(Reference(left),Reference(right),(float)(frame-left)/(right-left)) :
            Blend(Reference(frame-1),Reference(frame+1),.5f);
        return Blend(current,target,weight);
    }
}
