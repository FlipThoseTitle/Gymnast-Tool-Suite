namespace Gymnast_Tool_Suite.Core;

internal enum ConnectionMode { Chain, All, Skeleton }

internal static class Creation
{
    static IEnumerable<(Element, Element)> Connections(string type, Element[] nodes, Element[] existing, ConnectionMode mode)
    {
        if (mode == ConnectionMode.Skeleton)
        {
            var byName = nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);
            foreach (var (start, end) in SkeletonMuscles.Pairs)
                if (byName.TryGetValue(start, out var a) && byName.TryGetValue(end, out var b))
                    yield return (a, b);
            yield break;
        }
        if (mode == ConnectionMode.All)
        {
            for (int i = 0; i < nodes.Length; i++)
                for (int j = i + 1; j < nodes.Length; j++)
                    yield return (nodes[i], nodes[j]);
            yield break;
        }
        if (type == "Edge" || nodes.Length == 2)
        {
            for (int i = 1; i < nodes.Length; i++) yield return (nodes[i-1], nodes[i]);
            yield break;
        }

        // Box selections may list joints out of order. Follow selected structural
        // edges, skipping junctions so a hub never braces all its limbs together.
        var neighbors = nodes.ToDictionary(n => n.Name, _ => new HashSet<string>());
        foreach (var edge in existing)
        {
            if (edge.Type != "Edge") continue;
            string a = edge["End1"], b = edge["End2"];
            if (a == b || !neighbors.ContainsKey(a) || !neighbors.ContainsKey(b)) continue;
            neighbors[a].Add(b);
            neighbors[b].Add(a);
        }
        if (neighbors.Values.All(set => set.Count == 0))
        {
            // Before edges exist the user's selection defines the chain.
            for (int i = 2; i < nodes.Length; i++) yield return (nodes[i-2], nodes[i]);
            yield break;
        }
        var selected = nodes.ToDictionary(n => n.Name);
        foreach (var joint in nodes)
        {
            var ends = neighbors[joint.Name];
            if (ends.Count == 2) yield return (selected[ends.First()], selected[ends.Last()]);
        }
    }

    // Weapon rig order: node 2 is the pivot, nodes 1, 3 and 4 define +Y, +Z and +X.
    internal static V[] TetrahedronPoints(V origin, bool ground, Element[]? nodes = null)
    {
        V size = new(50, 100, 50);
        if (nodes is { Length: > 0 })
        {
            V min = nodes[0].Position, max = min;
            foreach (var node in nodes)
            {
                min = V.Min(min, node.Position);
                max = V.Max(max, node.Position);
            }
            // Each far face uses at most one third of its axis, so even the
            // opposite box corner lies inside the tetrahedron. A single point
            // sits at the centroid of a standard weapon rig.
            origin = min - size / 4;
            size += 3 * (max - min);
        }
        if (ground) origin.Y = Math.Max(0, origin.Y);
        return [origin + size.Y * V.UnitY, origin, origin + size.Z * V.UnitZ, origin + size.X * V.UnitX];
    }

    internal static void SetCenter(Element center, Element[] children)
    {
        center.SetChildren(children);
        if (children.Length == 0) return;
        float mass = children.Sum(n => n.F("Mass",1));
        center.Set("Mass",mass);
        center.Position = children.Aggregate(V.Zero,(sum,n) => sum+n.Position*
            (mass > 0 ? n.F("Mass",1)/mass : 1f/children.Length));
    }

    internal static List<Element> Build(Model model, string type, Element[] nodes, Element[] links,
        V origin, V right, V up, ConnectionMode mode = ConnectionMode.Chain, bool ground = false)
    {
        var names = model.Index().Keys.ToHashSet();
        Dictionary<string,int> counters = [];
        List<Element> result = [];
        Element Add(string kind, V position = default)
        {
            int next = counters.GetValueOrDefault(kind);
            string name;
            if (kind == "CenterOfMass" && names.Add("COM")) name = "COM";
            else
            {
                do name = kind + "-" + ++next; while (!names.Add(name));
                counters[kind] = next;
            }
            var item = Element.Create(name, kind is "MacroNode" or "CenterOfMass" ? "Node" : kind, position);
            item["Type"] = kind;
            result.Add(item);
            return item;
        }
        Element Link(string kind, Element a, Element b)
        {
            var link = Add(kind);
            link["End1"] = a.Name; link["End2"] = b.Name;
            link.Set("Length", V.Distance(a.Position, b.Position));
            link["Fixed"] = "0"; link["Visible"] = "1";
            link["Collisible"] = kind == "Edge" ? "1" : "0";
            return link;
        }
        void Capsule(Element link)
        {
            var cap = Add("Capsule");
            cap["Edge"] = link.Name;
            cap["Radius1"] = cap["Radius2"] = "4";
            cap["Margin1"] = cap["Margin2"] = "0";
        }
        if (type == "Tetrahedron")
        {
            var corners = TetrahedronPoints(origin, ground, nodes).Select(p => Add("Node",p)).ToArray();
            for (int i=0;i<corners.Length;i++)
                for (int j=0;j<i;j++) Link("Edge",corners[i],corners[j]);
            return result;
        }
        if (type is "Node" or "MacroNode" or "CenterOfMass")
        {
            if (type == "MacroNode" && nodes.Length > 0)
                origin = nodes.Aggregate(V.Zero,(sum,n) => sum+n.Position/nodes.Length);
            var point = Add(type, origin);
            if (type == "MacroNode") point.SetChildren(nodes);
            if (type == "CenterOfMass") SetCenter(point,nodes);
            return result;
        }
        if (type == "Capsule" && links.Length > 0)
        {
            foreach (var link in links) Capsule(link);
            return result;
        }
        if (nodes.Length == 0 && mode == ConnectionMode.Chain)
        {
            nodes = [Add("Node", origin - right * 15), Add("Node", origin + right * 15)];
            if (type == "Triangle") nodes = [.. nodes, Add("Node", origin + up * 26)];
        }
        var existing = model.Items.Where(e => e.Type is "Edge" or "Muscle").ToArray();
        if (type == "Capsule")
        {
            var a = nodes[0]; var b = nodes[1];
            var edge = existing.FirstOrDefault(e => e.Type == "Edge" &&
                (e["End1"] == a.Name && e["End2"] == b.Name || e["End1"] == b.Name && e["End2"] == a.Name));
            Capsule(edge ?? Link("Edge", a, b));
            return result;
        }
        if (type is "Edge" or "Muscle")
        {
            var pairs = existing.Select(e => (e["End1"], e["End2"])).ToHashSet();
            bool matched = false;
            foreach (var (a,b) in Connections(type, nodes, existing, mode))
            {
                matched = true;
                if (pairs.Contains((b.Name,a.Name)) || !pairs.Add((a.Name,b.Name))) continue;
                Link(type,a,b);
            }
            if (!matched && mode == ConnectionMode.Skeleton)
                throw new InvalidDataException("No matching skeleton node pairs were found in the active XML.");
            return result;
        }
        static (string,string,string) Face(string a, string b, string c)
        {
            if (string.CompareOrdinal(a,b) > 0) (a,b) = (b,a);
            if (string.CompareOrdinal(b,c) > 0) (b,c) = (c,b);
            return string.CompareOrdinal(a,b) > 0 ? (b,a,c) : (a,b,c);
        }
        var faces = model.Items.Where(e => e.Type == "Triangle")
            .Select(t => Face(t["Node1"], t["Node2"], t["Node3"])).ToHashSet();
        for (int i = 0; i < nodes.Length; i++)
            for (int j = i+1; j < nodes.Length; j++)
            {
                var a = nodes[i]; var b = nodes[j];
                for (int k = j+1; k < nodes.Length; k++)
                {
                    var c = nodes[k];
                    if (faces.Contains(Face(a.Name,b.Name,c.Name))) continue;
                    var face = Add("Triangle");
                    face["Node1"] = a.Name; face["Node2"] = b.Name; face["Node3"] = c.Name;
                }
            }
        return result;
    }
}
