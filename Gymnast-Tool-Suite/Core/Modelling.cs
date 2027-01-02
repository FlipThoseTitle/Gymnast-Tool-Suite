namespace Gymnast_Tool_Suite.Core;

internal static class Modelling
{
    static string[] Corners(Element f) => [f["Node1"], f["Node2"], f["Node3"]];

    internal static V RegionNormal(Model model, IEnumerable<Element> faces)
    {
        var index = model.Index();
        var sum = V.Zero;
        foreach (var face in faces)
        {
            var a = index[face["Node1"]].Position;
            sum += V.Cross(index[face["Node2"]].Position-a,index[face["Node3"]].Position-a);
        }
        return sum.LengthSquared() > 1e-12f && float.IsFinite(sum.LengthSquared()) ? V.Normalize(sum) : default;
    }

    // A convex planar perimeter has four turns of the same sign. Keep the
    // first corner and the user's winding when already in perimeter order.
    internal static Element[] FillQuad(Model model, Element[] nodes)
    {
        var center = nodes.Aggregate(V.Zero,(v,n) => v+n.Position)/4;
        var a = nodes[0].Position;
        var normal = V.Cross(nodes[1].Position-a,nodes[2].Position-a);
        if (!(normal.LengthSquared() > 1e-10f)) return [];
        normal = V.Normalize(normal);
        if (Math.Abs(V.Dot(nodes[3].Position-a,normal)) > .0001f) return [];
        var x = a-center;
        var y = V.Cross(normal,x);
        var ring = nodes.OrderBy(n => MathF.Atan2(V.Dot(n.Position-center,y),V.Dot(n.Position-center,x))).ToArray();
        for (int i = 0; i < 4; i++)
        {
            var p = ring[i].Position;
            var turn = V.Cross(ring[(i+1)%4].Position-p,ring[(i+2)%4].Position-p);
            if (!(V.Dot(turn,normal) > .00001f)) return [];
        }
        var names = nodes.Select(n => n.Name).ToHashSet();
        if (model.Items.Any(f => f.Type == "Triangle" && Corners(f).All(names.Contains))) return [];
        int start = Array.IndexOf(ring,nodes[0]);
        var taken = model.Index().Keys.ToHashSet();
        Element Face(int b,int c)
        {
            var face = Element.Create(Model.Unique(taken,"Triangle-"),"Triangle");
            face["Node1"] = nodes[0].Name;
            face["Node2"] = ring[(start+b)%4].Name;
            face["Node3"] = ring[(start+c)%4].Name;
            return face;
        }
        return [Face(1,2),Face(2,3)];
    }

    static (string,string) Pair(string a,string b) => string.CompareOrdinal(a,b)<0 ? (a,b) : (b,a);
    static IEnumerable<(string,string)> Sides(Element f)
    {
        yield return Pair(f["Node1"],f["Node2"]);
        yield return Pair(f["Node2"],f["Node3"]);
        yield return Pair(f["Node3"],f["Node1"]);
    }

    // A preview owns all new items. Only its moving end is selected.
    internal sealed record Geometry(Element[] Items, Element[] Selection, Element[] Bridges, Element[] Bases)
    {
        internal void FinishBases(Model model)
        {
            // A loose sheet needs a back cap. A patch already attached to
            // other faces must instead leave an opening at its old position.
            var external = model.Items.Except(Items).Except(Bases).Where(n => n.Type == "Triangle")
                .SelectMany(Sides).ToHashSet();
            var neighbors = Bases.SelectMany(f => Sides(f).Select(side => (side,f))).ToLookup(p => p.side,p => p.f);
            var index = model.Index();
            var generated = Items.Where(n => n.Type == "Triangle").SelectMany(f => Sides(f).Select(side => (side,f)))
                .ToLookup(p => p.side,p => p.f);
            var ends = Bridges.ToDictionary(e => e["End1"],e => e["End2"]);
            var visited = new HashSet<Element>();
            static void Flip(Element f) => (f["Node2"],f["Node3"]) = (f["Node3"],f["Node2"]);
            foreach (var seed in Bases)
            {
                if (!visited.Add(seed)) continue;
                var patch = new List<Element> { seed };
                for (int i = 0; i < patch.Count; i++)
                    foreach (var side in Sides(patch[i]))
                        foreach (var other in neighbors[side])
                            if (visited.Add(other)) patch.Add(other);
                if (patch.SelectMany(Sides).Any(external.Contains))
                {
                    foreach (var f in patch) model.Parts.First(p => p.Items.Contains(f)).Items.Remove(f);
                    continue;
                }
                var a = seed["Node1"];
                var travel = index[ends[a]].Position-index[a].Position;
                if (V.Dot(RegionNormal(model,patch),travel) >= 0)
                    patch.ForEach(Flip);
                else
                {
                    // Each new triangle includes a base edge or a copied edge.
                    var reverse = new HashSet<Element>();
                    foreach (var (u,v) in patch.SelectMany(Sides))
                    {
                        reverse.UnionWith(generated[Pair(u,v)]);
                        reverse.UnionWith(generated[Pair(ends[u],ends[v])]);
                    }
                    foreach (var f in reverse) Flip(f);
                }
            }
        }

        internal bool Valid(Model model)
        {
            var index = model.Index();
            if (Bases.Length > 0)
            {
                var ends = Bridges.ToDictionary(e => e["End1"],e => e["End2"]);
                foreach (var face in Bases)
                {
                    var a = index[face["Node1"]].Position;
                    var normal = V.Cross(index[face["Node2"]].Position-a,index[face["Node3"]].Position-a);
                    var travel = index[ends[face["Node1"]]].Position-a;
                    if (!(Math.Abs(V.Dot(normal,travel)) > .00001f*normal.Length())) return false;
                }
            }
            foreach (var edge in Bridges)
            {
                float length = V.Distance(index[edge["End1"]].Position,index[edge["End2"]].Position);
                if (!float.IsFinite(length) || length < .0001f) return false;
                edge.Set("Length",length);
            }
            foreach (var face in Items.Where(n => n.Type == "Triangle" && Bridges.Length > 0))
            {
                var a = index[face["Node1"]].Position;
                var area = V.Cross(index[face["Node2"]].Position-a,index[face["Node3"]].Position-a);
                if (!float.IsFinite(area.LengthSquared()) || area.LengthSquared() < 1e-12f) return false;
            }
            return true;
        }
    }

    internal static Geometry BeginGeometry(Model model, Element[] selection, bool extrude)
    {
        var index = model.Index();
        var vertices = model.Vertices(selection);
        var group = selection.Union(vertices).ToHashSet();
        foreach (var cap in selection.Where(n => n.Type == "Capsule"))
            if (index.TryGetValue(cap["Edge"],out var link)) group.Add(link);

        // Include the topology defined by selected vertices, even in node mode.
        var perimeter = selection.Where(n => n.Type == "Triangle").SelectMany(Sides).ToHashSet();
        bool infer = selection.All(n => n.Type == "Node");
        var names = vertices.Select(n => n.Name).ToHashSet();
        foreach (var item in model.Items)
        {
            if (item.Type == "Edge" && (perimeter.Contains(Pair(item["End1"],item["End2"])) ||
                infer && names.Contains(item["End1"]) && names.Contains(item["End2"])))
                group.Add(item);
            if (infer && item.Type == "Triangle" && names.Contains(item["Node1"]) &&
                names.Contains(item["Node2"]) && names.Contains(item["Node3"])) group.Add(item);
        }

        var taken = index.Keys.ToHashSet();
        var sources = model.Items.Where(group.Contains).ToArray();
        var map = sources.ToDictionary(n => n.Name,n => Model.Unique(taken,extrude ? n.Type+"-" : n.Name+"-"));
        var copies = new Dictionary<Element,Element>();
        foreach (var source in sources)
        {
            Element copy = new() { Name = map[source.Name], A = new(source.A),
                MacroOffset = source.MacroOffset, Orientation = source.Orientation };
            copy.Remap(map);
            copies[source] = copy;
        }
        List<Element> items = [.. copies.Values], bridges = [];
        if (extrude)
        {
            foreach (var node in vertices)
            {
                var edge = Element.Create(Model.Unique(taken,"Edge-"),"Edge");
                edge["End1"] = node.Name;
                edge["End2"] = map[node.Name];
                edge["Length"] = edge["Fixed"] = "0";
                edge["Visible"] = edge["Collisible"] = "1";
                items.Add(edge);
                bridges.Add(edge);
            }

            // XML faces are triangles. Split each side into two, omitting
            // internal sides shared by adjacent selected faces.
            var sides = new Dictionary<(string,string),(string A,string B,int Count)>();
            void Side(string a,string b,bool face)
            {
                var key = string.CompareOrdinal(a,b)<0 ? (a,b) : (b,a);
                if (face) sides[key] = (a,b,sides.GetValueOrDefault(key).Count+1);
                else sides.TryAdd(key,(a,b,0));
            }
            foreach (var source in sources)
            {
                if (source.Type == "Edge") Side(source["End1"],source["End2"],false);
                if (source.Type != "Triangle") continue;
                Side(source["Node1"],source["Node2"],true);
                Side(source["Node2"],source["Node3"],true);
                Side(source["Node3"],source["Node1"],true);
            }
            void Face(string a,string b,string c)
            {
                var face = Element.Create(Model.Unique(taken,"Triangle-"),"Triangle");
                face["Node1"] = a; face["Node2"] = b; face["Node3"] = c;
                items.Add(face);
            }
            foreach (var (a,b,count) in sides.Values)
                if (count < 2)
                {
                    Face(a,b,map[b]);
                    Face(a,map[b],map[a]);
                }
        }
        return new(items.ToArray(),selection.Select(n => copies[n]).ToArray(),bridges.ToArray(),
            extrude ? sources.Where(n => n.Type == "Triangle").ToArray() : []);
    }

    // Links store rest lengths in XML. A pose transform normally preserves them.
    internal static bool ResizeLinks(Model model, Dictionary<Element,V> before)
    {
        var changes = new List<(Element Link,float Length)>();
        var nodes = before.Keys.ToDictionary(n => n.Name);
        var changed = before.Where(pair => pair.Key.Position != pair.Value).Select(pair => pair.Key.Name).ToHashSet();
        if (changed.Any(name => !float.IsFinite(nodes[name].Position.LengthSquared()))) return false;
        foreach (var face in model.Items.Where(n => n.Type == "Triangle"))
        {
            var corners = Corners(face);
            if (!corners.Any(changed.Contains) || !corners.All(nodes.ContainsKey)) continue;
            var a = nodes[corners[0]].Position;
            var area = V.Cross(nodes[corners[1]].Position-a,nodes[corners[2]].Position-a);
            if (!float.IsFinite(area.LengthSquared()) || area.LengthSquared() < 1e-12f) return false;
        }
        foreach (var link in model.Items)
        {
            if (link.Type is not ("Edge" or "Muscle") ||
                !nodes.TryGetValue(link["End1"],out var a) || !nodes.TryGetValue(link["End2"],out var b)) continue;
            if (a.Position == before[a] && b.Position == before[b]) continue;
            var length = V.Distance(a.Position,b.Position);
            if (!float.IsFinite(length) || length < .0001f) return false;
            if (Math.Abs(length - V.Distance(before[a],before[b])) > .00001f)
                changes.Add((link,length));
        }
        foreach (var (link,length) in changes) link.Set("Length",length);
        return true;
    }

    // Traverse structural connections only. A long-range muscle should not
    // join two otherwise separate pieces of the rig.
    internal static Element[] Linked(Model model, IEnumerable<Element> selection)
    {
        var members = model.Vertices(selection).Where(n => !n.IsBlock).Select(n => n.Name).ToHashSet();
        var connections = new Dictionary<string,List<string>>();
        void Join(string a,string b)
        {
            if (!connections.TryGetValue(a,out var list)) connections[a] = list = [];
            list.Add(b);
        }
        foreach (var item in model.Items)
        {
            if (item.Type == "Edge")
            {
                Join(item["End1"],item["End2"]);
                Join(item["End2"],item["End1"]);
            }
            if (item.Type == "Triangle")
            {
                Join(item["Node1"],item["Node2"]);
                Join(item["Node2"],item["Node3"]);
                Join(item["Node3"],item["Node1"]);
            }
        }
        var queue = new Queue<string>(members);
        while (queue.TryDequeue(out var name))
            if (connections.TryGetValue(name,out var neighbors))
                foreach (var neighbor in neighbors)
                    if (members.Add(neighbor)) queue.Enqueue(neighbor);
        var links = model.Items.Where(e => e.Type is "Edge" or "Muscle" &&
            members.Contains(e["End1"]) && members.Contains(e["End2"])).Select(e => e.Name).ToHashSet();
        return model.Items.Where(e => members.Contains(e.Name) || links.Contains(e.Name) ||
            e.Type == "Triangle" && members.Contains(e["Node1"]) ||
            e.Type == "Capsule" && links.Contains(e["Edge"])).ToArray();
    }
}
