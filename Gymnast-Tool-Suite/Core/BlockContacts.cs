using System.Numerics;
namespace Gymnast_Tool_Suite.Core;

// Swept separating-axis tests. A link or triangle can hit the middle of a
// block even when every vertex lies outside it at both ends of the step.
internal sealed class BlockContacts
{
    readonly Model owner;
    readonly Dictionary<Model,Dictionary<string,V>> world = [];
    readonly Dictionary<Model,(V Min,V Max)> bounds = [];
    readonly Dictionary<Model,float> padding = [];
    readonly HashSet<Model> unbounded = [];
    readonly bool ownsBox;
    readonly List<(Model Model, Element Cube)> boxes = [];
    readonly (V Half,float Rise)[] dimensions;
    readonly record struct Shape(Element Item,string[] Names);
    readonly Dictionary<Model,List<Shape>> shapes = [];
    readonly Dictionary<Model,string[]> points = [];

    public BlockContacts(SceneData scene, Model owner)
    {
        this.owner = owner;
        ownsBox = owner.Items.Any(e=>e.IsBlock && Floor.Enabled(e));
        foreach (var model in scene.Models)
        {
            if (!ownsBox && model!=owner)
            {
                foreach (var box in model.Items)
                    if (box.IsBlock && Floor.Enabled(box)) boxes.Add((model,box));
                continue;
            }
            var index = model.Index();
            points[model]=index.Values.Where(n=>n.Point && !n.IsBlock).Select(n=>n.Name).ToArray();
            List<Shape> group = [];
            foreach (var item in model.Items)
            {
                if (item.IsBlock) { if (Floor.Enabled(item)) boxes.Add((model,item)); continue; }
                if (!Floor.Enabled(item)) continue;
                string[] names;
                if (item.Point) names = [item.Name];
                else if (item.Type == "Triangle") names = [item["Node1"],item["Node2"],item["Node3"]];
                else
                {
                    var link = item;
                    if (item.Type == "Capsule" && (!index.TryGetValue(item["Edge"],out link) || !Floor.Enabled(link))) continue;
                    if (link.Type is not ("Edge" or "Muscle")) continue;
                    if (item.Type=="Capsule")
                    {
                        float radius=Math.Max(item.F("Radius1",3),item.F("Radius2",3));
                        padding[model]=Math.Max(padding.GetValueOrDefault(model),radius);
                        if (item.F("Margin1") is <0 or >1 || item.F("Margin2") is <0 or >1) unbounded.Add(model);
                    }
                    names = [link["End1"],link["End2"]];
                }
                if (names.All(name => index.TryGetValue(name,out var n) && n.Point)) group.Add(new(item,names));
            }
            if (group.Count>0) shapes[model]=group;
        }
        dimensions=boxes.Select(b=>(Blocks.Size(b.Cube)*.5f,Blocks.Rise(b.Cube))).ToArray();
    }

    public bool Any => boxes.Count != 0;

    public void Resolve(Dictionary<string,V> pose, Dictionary<string,V>? before = null,
        Func<string,bool>? mobile = null, Func<Model,Dictionary<string,V>>? other = null,
        int? translationAxis = null, Func<Element,Quaternion>? rotation = null,
        Func<string,V,V,V>? contact = null, bool rigidGroup = false)
    {
        if (!Any) return;
        world.Clear();
        world[owner] = pose;
        foreach (var (model,_) in boxes)
            if (!world.ContainsKey(model)) world[model] = other?.Invoke(model) ?? model.Positions();
        if (ownsBox)
            foreach (var model in shapes.Keys)
                if (!world.ContainsKey(model)) world[model] = other?.Invoke(model) ?? model.Positions();

        // Broad phase includes both ends of the sweep and the largest capsule.
        // Extrapolated capsule margins and active edits use the exact tests.
        bounds.Clear();
        bool Nearby(Model model,V from,V to,float radius)
        {
            if (!shapes.ContainsKey(model)) return false;
            if (rotation==null || translationAxis.HasValue || unbounded.Contains(model)) return true;
            if (!bounds.TryGetValue(model,out var range))
            {
                V lo=new(float.MaxValue), hi=new(float.MinValue);
                foreach (var name in points[model])
                {
                    var p=world[model][name];
                    var start=Old(model,name);
                    lo=V.Min(lo,V.Min(p,start)); hi=V.Max(hi,V.Max(p,start));
                }
                var pad=new V(padding.GetValueOrDefault(model));
                bounds[model]=range=(lo-pad,hi+pad);
            }
            var r=new V(radius);
            V loBox=V.Min(from,to)-r, hiBox=V.Max(from,to)+r;
            return loBox.X<=range.Max.X && loBox.Y<=range.Max.Y && loBox.Z<=range.Max.Z &&
                   hiBox.X>=range.Min.X && hiBox.Y>=range.Min.Y && hiBox.Z>=range.Min.Z;
        }
        V Old(Model m,string name) => m == owner && before != null ? before.GetValueOrDefault(name,pose[name]) : world[m][name];
        bool Moves(Model m,string name) => m == owner && (mobile == null || mobile(name));
        // A label drag has one degree of freedom. Move all selected points
        // immediately so later shapes see the already corrected position.
        var group = rigidGroup || translationAxis.HasValue ? pose.Keys.Where(n => Moves(owner,n)).ToArray() : null;
        void ShiftGroup(V push)
        {
            if (translationAxis is not int axis)
            {
                foreach (var name in group!) pose[name] += push;
                return;
            }
            if (Math.Abs(push[axis]) < 1e-7f) return;
            V shift = default;
            shift[axis] = push.LengthSquared()/push[axis];
            foreach (var name in group!) pose[name] += shift;
        }
        Span<V> last = stackalloc V[3], now = stackalloc V[3];
        for (int pass=0;pass<5;pass++)
        {
            bool changed = false;
            for (int i=0;i<boxes.Count;i++)
            {
                var (m,cube) = boxes[i];
                // Live and bake caches last until the next edit. Gizmo drags
                // can still resize a shape between two calls to Resolve.
                var (half,rise) = rotation==null ? (Blocks.Size(cube)*.5f,Blocks.Rise(cube)) : dimensions[i];
                bool moveBox = Moves(m,cube.Name);

                var orientation = rotation?.Invoke(cube) ?? cube.Rotation;
                var inverse = Quaternion.Conjugate(orientation);
                for (int j=i+1;ownsBox && j<boxes.Count;j++)
                {
                    var (target,box) = boxes[j];
                    bool moveOther = Moves(target,box.Name);
                    if (!moveBox && !moveOther) continue;
                    now[0] = world[target][box.Name]-world[m][cube.Name];
                    last[0] = Old(target,box.Name)-Old(m,cube.Name);
                    var (otherHalf,otherRise)=rotation==null ? (Blocks.Size(box)*.5f,Blocks.Rise(box)) : dimensions[j];
                    V travel=now[0]-last[0];
                    float t=travel.LengthSquared()>0 ? Math.Clamp(-V.Dot(last[0],travel)/travel.LengthSquared(),0,1) : 0;
                    float reach=half.Length()+otherHalf.Length();
                    if ((last[0]+travel*t).LengthSquared()>reach*reach) continue;
                    var relative = inverse*(rotation?.Invoke(box) ?? box.Rotation);
                    last[0] = V.Transform(last[0],inverse);
                    now[0] = V.Transform(now[0],inverse);
                    V push = V.Transform(Contact(last[..1],now[..1],half,rise,otherHalf,
                        otherRise,relative:relative),orientation);
                    if (push == default) continue;
                    if (group != null)
                    {
                        if (moveBox != moveOther) { ShiftGroup(moveBox ? -push : push); changed = true; }
                        continue;
                    }
                    changed = true;
                    if (moveBox && moveOther) push *= .5f;
                    if (moveOther) pose[box.Name] += push;
                    if (moveBox) pose[cube.Name] -= push;
                }
                foreach (var (target,items) in shapes)
                {
                    if (!moveBox && target != owner) continue;
                    if (!Nearby(target,Old(m,cube.Name),world[m][cube.Name],half.Length())) continue;
                    foreach (var (item,names) in items)
                    {
                        bool movable = false;
                        for (int k=0;k<names.Length;k++)
                        {
                            now[k] = V.Transform(world[target][names[k]]-world[m][cube.Name],inverse);
                            last[k] = V.Transform(Old(target,names[k])-Old(m,cube.Name),inverse);
                            movable |= Moves(target,names[k]);
                        }
                        if (!movable && !moveBox) continue;
                        float radius = 0;
                        if (item.Type == "Capsule")
                        {
                            float r = item.F("Radius1",3);
                            radius = Math.Max(r,item.F("Radius2",r));
                            Trim(last,item); Trim(now,item);
                        }
                        V push = V.Transform(Contact(last[..names.Length],now[..names.Length],half,rise,radius:radius),orientation);
                        if (push == default) continue;
                        if (group != null)
                        {
                            if (moveBox != movable) { ShiftGroup(moveBox ? -push : push); changed = true; }
                            continue;
                        }
                        changed = true;
                        if (moveBox && movable) push *= .5f;
                        if (moveBox) pose[cube.Name] -= push;
                        if (movable) bounds.Remove(target);
                        if (movable)
                            foreach (string name in names)
                                if (Moves(target,name))
                                {
                                    V point = pose[name]+push;
                                    pose[name] = contact?.Invoke(name,point,push) ?? point;
                                }
                    }
                }
            }
            if (!changed) break;
            bounds.Clear();
        }
    }

    static void Trim(Span<V> pair, Element capsule)
    {
        V a = pair[0], b = pair[1];
        pair[0] = V.Lerp(a,b,capsule.F("Margin1"));
        pair[1] = V.Lerp(b,a,capsule.F("Margin2"));
    }

    // Only the upper left corner is cut away. Its projection loses either
    // the vertical drop or the horizontal run to the opposite top corner.
    static float Support(V axis, V half, float rise)
    {
        float result = V.Dot(V.Abs(axis), half);
        return axis.X < 0 && axis.Y > 0 ? result - Math.Min(-axis.X * 2 * half.X, axis.Y * rise) : result;
    }

    static V Contact(ReadOnlySpan<V> from, ReadOnlySpan<V> to, V half, float rise,
        V other = default, float otherRise = 0, float radius = 0, Quaternion? relative = null)
    {
        Span<V> axes = stackalloc V[24];
        axes[0]=V.UnitX; axes[1]=V.UnitY; axes[2]=V.UnitZ;
        int count=3;
        V incline = new(2*half.X, rise, 0);
        if (rise > 0) axes[count++] = new V(-rise, 2*half.X, 0);
        var orientation = relative ?? Quaternion.Identity;
        if (otherRise > 0) axes[count++] = V.Transform(new V(-otherRise, 2*other.X, 0),orientation);
        if (!orientation.IsIdentity)
        {
            // Both sets of face normals plus the cross-products of edge directions.
            for (int i=0;i<(otherRise>0 ? 4 : 3);i++)
            {
                V edge = V.Transform(i<3 ? axes[i] : new V(2*other.X,otherRise,0),orientation);
                if (i<3) axes[count++] = edge;
                for (int j=0;j<3;j++) axes[count++] = V.Cross(edge,axes[j]);
                if (rise>0) axes[count++] = V.Cross(edge,incline);
            }
        }
        if (to.Length==3) axes[count++] = V.Cross(to[1]-to[0],to[2]-to[0]);
        if (to.Length>1)
            for (int i=0; i<(to.Length==2?1:3);i++)
            {
                V edge = to[(i+1)%to.Length]-to[i];
                for (int k=0;k<3;k++) axes[count++] = V.Cross(edge,axes[k]);
                if (rise > 0) axes[count++] = V.Cross(edge,incline);
            }
        float enter = 0, exit = 1, depth = float.MaxValue;
        V overlap = default, impact = default;
        for (int i=0;i<count;i++)
        {
            if (axes[i].LengthSquared()<1e-10f) continue;
            V axis = V.Normalize(axes[i]);
            float oldMin = float.MaxValue, oldMax = float.MinValue, min = float.MaxValue, max = float.MinValue;
            for (int k=0;k<to.Length;k++)
            {
                float a=V.Dot(axis,from[k]), b=V.Dot(axis,to[k]);
                oldMin=Math.Min(oldMin,a); oldMax=Math.Max(oldMax,a);
                min=Math.Min(min,b); max=Math.Max(max,b);
            }
            for (int side=0;side<2;side++)
            {
                V normal = side==0 ? axis : -axis;
                float extent = Support(normal,half,rise) + Support(V.Transform(-normal,Quaternion.Conjugate(orientation)),other,otherRise) + radius;
                float start = side==0 ? extent-oldMin : extent+oldMax;
                float end = side==0 ? extent-min : extent+max;
                if (end<=0 && start<=0) return default;
                if (end<depth) { depth=end; overlap=normal*end; }
                if (start<=0)
                {
                    float t = start/(start-end);
                    if (t>=enter) { enter=t; impact=normal*end; }
                }
                else if (end<=0) exit=Math.Min(exit,start/(start-end));
                if (exit<=enter) return default;
            }
        }
        if (impact!=default) return impact;
        return depth > .00001f ? overlap : default;
    }
}
