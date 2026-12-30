namespace Gymnast_Tool_Suite.Core;

// Swept separating-axis tests. A link or triangle can hit the middle of a
// block even when every vertex lies outside it at both ends of the step.
internal sealed class BlockContacts
{
    readonly Model owner;
    readonly List<(Model Model, Element Cube)> boxes = [];
    readonly List<(Model Model, Element Item, string[] Names)> shapes = [];

    public BlockContacts(SceneData scene, Model owner)
    {
        this.owner = owner;
        foreach (var model in scene.Models)
        {
            var index = model.Index();
            foreach (var item in model.Items)
            {
                if (item.Type == "Cube") { boxes.Add((model,item)); continue; }
                if (!Floor.Enabled(item)) continue;
                string[] names;
                if (item.Point) names = [item.Name];
                else if (item.Type == "Triangle") names = [item["Node1"],item["Node2"],item["Node3"]];
                else
                {
                    var link = item;
                    if (item.Type == "Capsule" && (!index.TryGetValue(item["Edge"],out link) || !Floor.Enabled(link))) continue;
                    if (link.Type is not ("Edge" or "Muscle")) continue;
                    names = [link["End1"],link["End2"]];
                }
                if (names.All(name => index.TryGetValue(name,out var n) && n.Point)) shapes.Add((model,item,names));
            }
        }
    }

    public bool Any => boxes.Count != 0;

    public void Resolve(Dictionary<string,V> pose, Dictionary<string,V>? before = null,
        Func<string,bool>? mobile = null, Func<Model,Dictionary<string,V>>? other = null,
        int? translationAxis = null)
    {
        if (!Any) return;
        Dictionary<Model,Dictionary<string,V>> world = new() { [owner] = pose };
        foreach (var (model,_) in boxes)
            if (!world.ContainsKey(model)) world[model] = other?.Invoke(model) ?? model.Positions();
        if (boxes.Any(b => b.Model == owner))
            foreach (var (model,_,_) in shapes)
                if (!world.ContainsKey(model)) world[model] = other?.Invoke(model) ?? model.Positions();

        V Old(Model m,string name) => m == owner && before != null ? before.GetValueOrDefault(name,pose[name]) : world[m][name];
        bool Moves(Model m,string name) => m == owner && (mobile == null || mobile(name));
        // A label drag has one degree of freedom. Move all selected points
        // immediately so later shapes see the already corrected position.
        var group = translationAxis.HasValue ? pose.Keys.Where(n => Moves(owner,n)).ToArray() : null;
        void ShiftGroup(V push)
        {
            int axis = translationAxis!.Value;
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
                var half = Blocks.Size(cube)*.5f;
                bool moveBox = Moves(m,cube.Name);
                for (int j=i+1;j<boxes.Count;j++)
                {
                    var (target,box) = boxes[j];
                    bool moveOther = Moves(target,box.Name);
                    if (!moveBox && !moveOther) continue;
                    now[0] = world[target][box.Name]-world[m][cube.Name];
                    last[0] = Old(target,box.Name)-Old(m,cube.Name);
                    V push = Contact(last[..1],now[..1],half+Blocks.Size(box)*.5f);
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
                foreach (var (target,item,names) in shapes)
                {
                    if (!moveBox && target != owner) continue;
                    bool movable = false;
                    for (int k=0;k<names.Length;k++)
                    {
                        now[k] = world[target][names[k]]-world[m][cube.Name];
                        last[k] = Old(target,names[k])-Old(m,cube.Name);
                        movable |= Moves(target,names[k]);
                    }
                    if (!movable && !moveBox) continue;
                    V extent = half;
                    if (item.Type == "Capsule")
                    {
                        float r = item.F("Radius1",3);
                        extent += new V(Math.Max(r,item.F("Radius2",r)));
                        Trim(last,item); Trim(now,item);
                    }
                    V push = Contact(last[..names.Length],now[..names.Length],extent);
                    if (push == default) continue;
                    if (group != null)
                    {
                        if (moveBox != movable) { ShiftGroup(moveBox ? -push : push); changed = true; }
                        continue;
                    }
                    changed = true;
                    if (moveBox && movable) push *= .5f;
                    if (moveBox) pose[cube.Name] -= push;
                    if (movable)
                        foreach (string name in names)
                            if (Moves(target,name)) pose[name] += push;
                }
            }
            if (!changed) break;
        }
    }

    static void Trim(Span<V> pair, Element capsule)
    {
        V a = pair[0], b = pair[1];
        pair[0] = V.Lerp(a,b,capsule.F("Margin1"));
        pair[1] = V.Lerp(b,a,capsule.F("Margin2"));
    }

    static V Contact(ReadOnlySpan<V> from, ReadOnlySpan<V> to, V half)
    {
        Span<V> axes = stackalloc V[13];
        axes[0]=V.UnitX; axes[1]=V.UnitY; axes[2]=V.UnitZ;
        int count=3;
        if (to.Length==3) axes[count++] = V.Cross(to[1]-to[0],to[2]-to[0]);
        if (to.Length>1)
            for (int i=0; i<(to.Length==2?1:3);i++)
            {
                V edge = to[(i+1)%to.Length]-to[i];
                for (int k=0;k<3;k++) axes[count++] = V.Cross(edge,axes[k]);
            }
        float enter = 0, exit = 1, depth = float.MaxValue;
        V overlap = default, impact = default;
        for (int i=0;i<count;i++)
        {
            if (axes[i].LengthSquared()<1e-10f) continue;
            V axis = V.Normalize(axes[i]);
            float extent = V.Dot(V.Abs(axis),half);
            float oldMin = float.MaxValue, oldMax = float.MinValue, min = float.MaxValue, max = float.MinValue;
            for (int k=0;k<to.Length;k++)
            {
                float a=V.Dot(axis,from[k]), b=V.Dot(axis,to[k]);
                oldMin=Math.Min(oldMin,a); oldMax=Math.Max(oldMax,a);
                min=Math.Min(min,b); max=Math.Max(max,b);
            }
            for (int side=0;side<2;side++)
            {
                float start = side==0 ? extent-oldMin : extent+oldMax;
                float end = side==0 ? extent-min : extent+max;
                V normal = side==0 ? axis : -axis;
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
