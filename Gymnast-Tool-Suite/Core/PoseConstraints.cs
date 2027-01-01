namespace Gymnast_Tool_Suite.Core;

// Edit-time distance constraints. Contacts and lengths must converge together:
// clamping individual points after the last length pass would squash the rig.
internal static class PoseConstraints
{
    readonly record struct Bone(int A, int B, float Length, V Direction);
    readonly record struct Plane(int Node, V Normal, float Limit);

    internal static void Solve(Model model, Dictionary<string,V> pose, Dictionary<string,V>? before,
        HashSet<string>? floor, BlockContacts? blocks, Element? pivot = null, bool editing = false,
        HashSet<Element>? movable = null, bool preserveSample = false)
    {
        // Scrubbing writes the solved pose back to the model. Leave cloth at
        // its sampled position and omit its links so it cannot pull the rig.
        // Explicit edits and correction passes still choose their own nodes.
        bool sampling = !editing && movable == null;
        var nodes = model.Items.Where(n => n.Point && !n.IsBlock &&
            !(sampling && n.Type == "Node" && n.F("Cloth") != 0)).ToArray();
        var ids = nodes.Select((n,i) => (n.Name,i)).ToDictionary(x => x.Name,x => x.i);
        var target = nodes.Select(n => pose[n.Name]).ToArray();
        var points = (V[])target.Clone();
        // A timeline pin follows its sampled position, even when it changed
        // since the previous frame. Only an explicit edit can reposition it.
        var fixedNodes = nodes.Select(n => movable != null && !movable.Contains(n) || n == pivot || n.F("Fixed") != 0 &&
            !(editing && before != null && pose[n.Name] != before[n.Name])).ToArray();
        foreach (var part in model.Parts.Where(p => p.Anchor != null))
            foreach (var node in part.Nodes) fixedNodes[ids[node.Name]] = true;
        var graph = nodes.Select(_ => new List<int>()).ToArray();
        List<Bone> bones = [];
        foreach (var e in model.Items)
        {
            if (e.Type != "Edge" || !ids.TryGetValue(e["End1"],out int a) ||
                !ids.TryGetValue(e["End2"],out int b) || a == b || e.F("Length") <= 0) continue;
            if (e.F("Fixed") != 0) fixedNodes[a] = fixedNodes[b] = true;
            graph[a].Add(bones.Count);
            graph[b].Add(bones.Count);
            V old = before != null ? before[nodes[b].Name]-before[nodes[a].Name] : target[b]-target[a];
            // A dense imported pose can contain a deliberately closed hand
            // whose derived macro lengths cannot all match the XML rest pose.
            float length = preserveSample && before != null ? old.Length() : e.F("Length");
            bones.Add(new(a,b,length,Unit(old,V.UnitX)));
        }
        int Other(int id,int i) => bones[id].A == i ? bones[id].B : bones[id].A;
        // Solve only connected components touched by the edit.
        var active = new bool[nodes.Length];
        Queue<int> pending = new();
        for (int i=0;i<nodes.Length;i++)
        {
            if (before != null && target[i] == before[nodes[i].Name]) continue;
            if (!fixedNodes[i]) pending.Enqueue(i);
            else if (before != null)
                foreach (int id in graph[i]) pending.Enqueue(Other(id,i));
        }
        while (pending.TryDequeue(out int i))
        {
            if (active[i] || fixedNodes[i]) continue;
            active[i] = true;
            foreach (int id in graph[i]) pending.Enqueue(Other(id,i));
        }
        var links = bones.Where(b => active[b.A] || active[b.B]).ToArray();
        var grounded = Enumerable.Range(0,nodes.Length).Where(i => active[i] && floor?.Contains(nodes[i].Name)==true).ToArray();
        List<Plane> planes = [];
        bool Mobile(string name) => ids.TryGetValue(name,out int i) && active[i];
        V Contact(string name,V point,V push)
        {
            if (push.LengthSquared() > 1e-10f)
            {
                var normal = V.Normalize(push);
                planes.Add(new(ids[name],normal,V.Dot(point,normal)));
            }
            return point;
        }
        void Collide()
        {
            if (blocks?.Any != true) return;
            blocks.Resolve(pose,before,Mobile,contact:Contact);
            for (int i=0;i<nodes.Length;i++) points[i] = pose[nodes[i].Name];
        }
        void EnforceContacts()
        {
            foreach (int i in grounded) points[i].Y = Math.Max(0,points[i].Y);
            foreach (var plane in planes)
            {
                ref var p = ref points[plane.Node];
                p += plane.Normal * Math.Max(0,plane.Limit-V.Dot(p,plane.Normal));
            }
        }
        Collide();
        EnforceContacts();
        var rank = nodes.Select(n => n.F("Rank")).ToArray();
        // Once the pelvis itself hits a surface, limit the whole-body drag.
        // Let the limbs continue to bend, but never drive the torso through it.
        if (before != null && nodes.Any(n => n.Type == "CenterOfMass" && before[n.Name] != pose[n.Name]))
        {
            V limit = default;
            for (int i=0;i<nodes.Length;i++)
            {
                if (!active[i] || rank[i] != 0 || graph[i].Count == 0 ||
                    !graph[i].Any(id => rank[Other(id,i)] > 0)) continue;
                V correction = points[i]-target[i];
                if (correction.LengthSquared() > limit.LengthSquared()) limit = correction;
            }
            if (limit != default)
            {
                for (int i=0;i<nodes.Length;i++)
                    if (active[i]) pose[nodes[i].Name] = points[i] = target[i] += limit;
                planes.Clear();
                Collide();
                EnforceContacts();
            }
        }

        // A two-link limb can absorb displacement without crushing its terminal
        // cluster. Carry the whole foot or hand with its deepest contact, then
        // place the hinge on the intersection of the two length spheres.
        for (int h=0;h<nodes.Length;h++)
        {
            if (!active[h] || graph[h].Count != 2) continue;
            int upper = graph[h][0], lower = graph[h][1];
            if (rank[Other(upper,h)] > rank[Other(lower,h)]) (upper,lower) = (lower,upper);
            int root = Other(upper,h), tip = Other(lower,h);
            if (root == tip || rank[root] > rank[h] || rank[tip] < rank[h]) continue;
            if (rank[root] == rank[tip] && graph[tip].Count != 1) continue;
            HashSet<int> cluster = [tip];
            pending.Enqueue(tip);
            bool valid = true;
            V push = default;
            while (pending.TryDequeue(out int i))
            {
                if (!active[i] || i == root || i == h || rank[i] < rank[tip]) { valid = false; continue; }
                var delta = points[i]-target[i];
                if (delta.LengthSquared() > push.LengthSquared()) push = delta;
                foreach (int id in graph[i])
                    if (id != lower && cluster.Add(Other(id,i))) pending.Enqueue(Other(id,i));
            }
            if (!valid || push == default) continue;
            foreach (int i in cluster) points[i] = target[i]+push;
            var line = points[tip]-points[root];
            float span = line.Length(), a = bones[upper].Length, b = bones[lower].Length;
            if (span < 1e-5f || span > a+b || span < Math.Abs(a-b)) continue;
            V axis = line/span;
            V bend = Constraints.Bend(Unit(target[tip]-target[root],axis),axis,target[h]-target[root]);
            float along = (a*a-b*b+span*span)/(2*span);
            points[h] = points[root]+axis*along+bend*MathF.Sqrt(Math.Max(0,a*a-along*along));
        }

        // MacroNodes are derived from their drivers. Project a correction back
        // through the child coefficients instead of moving a disposable copy.
        var drivers = new (int Id,float Weight)[nodes.Length][];
        for (int i=0;i<nodes.Length;i++)
        {
            var n = nodes[i];
            if (n.Type != "MacroNode" || n.F("NodesCount") <= 0 || n.SegmentControl) continue;
            List<(int,float)> terms = [];
            for (int j=1;j<=n.F("NodesCount");j++)
            {
                if (!ids.TryGetValue(n["ChildNode"+j],out int child) || !n.A.ContainsKey("LCC"+j)) break;
                terms.Add((child,n.F("LCC"+j)));
            }
            if (terms.Count == n.F("NodesCount")) drivers[i] = terms.ToArray();
        }
        V Read(int i)
        {
            if (drivers[i] == null) return points[i];
            V sum = nodes[i].MacroOffset;
            foreach (var (child,w) in drivers[i]) sum += points[child]*w;
            return sum;
        }
        // The same driver may occur on both ends of a link. Its effective
        // coefficient is the difference, including negative LCC weights.
        var gradients = new (int Id,float Weight)[links.Length][];
        for (int k=0;k<links.Length;k++)
        {
            var link = links[k];
            if (drivers[link.A] == null && drivers[link.B] == null) continue;
            Dictionary<int,float> terms = [];
            void Add(int i,float sign)
            {
                if (drivers[i] == null) terms[i] = terms.GetValueOrDefault(i)+sign;
                else foreach (var (child,w) in drivers[i])
                    terms[child] = terms.GetValueOrDefault(child)+sign*w;
            }
            Add(link.A,1);
            Add(link.B,-1);
            float sum = terms.Where(t => active[t.Key]).Sum(t => t.Value*t.Value);
            gradients[k] = sum < 1e-8f ? [] : terms.Where(t => active[t.Key])
                .Select(t => (t.Key,t.Value/sum)).ToArray();
        }
        for (int outer=0;outer<6;outer++)
        {
            for (int pass=0;pass<160;pass++)
            {
                float worst = 0;
                for (int k=0;k<links.Length;k++)
                {
                    int index = pass%2==0 ? k : links.Length-1-k;
                    var link = links[index];
                    int a = link.A, b = link.B;
                    var d = Read(b)-Read(a);
                    float len = d.Length(), error = len-link.Length;
                    if (Math.Abs(error) < .00005f) continue;
                    worst = Math.Max(worst,Math.Abs(error));
                    V correction = (len>1e-6f ? d/len : link.Direction)*error;
                    if (gradients[index] is { } terms)
                    {
                        foreach (var (child,w) in terms) points[child] += correction*w;
                    }
                    else
                    {
                        if (active[a] && active[b]) correction *= .5f;
                        if (active[a]) points[a] += correction;
                        if (active[b]) points[b] -= correction;
                    }
                }
                EnforceContacts();
                if (worst < .0002f) break;
            }
            for (int i=0;i<nodes.Length;i++) pose[nodes[i].Name] = Read(i);
            int count = planes.Count;
            Collide();
            if (count == planes.Count) break;
        }
        model.UpdateCenters(pose);
    }

    static V Unit(V v,V fallback) => v.LengthSquared()>1e-10f ? V.Normalize(v) : fallback;
}
