namespace Gymnast_Tool_Suite.Core;

internal static class Modelling
{
    internal static (Element Node, Element Edge) Extrude(Model model, Element source, V point)
    {
        if (source.Type != "Node" || !float.IsFinite(V.Distance(source.Position,point)) ||
            V.DistanceSquared(source.Position,point) < 1e-8f)
            throw new InvalidDataException("Place the endpoint away from the starting node.");
        var names = model.Index().Keys.ToHashSet();
        var node = Element.Create(Model.Unique(names,"Node-"),"Node",point);
        var edge = Creation.Build(model,"Edge",[source,node],[],default,default,default).Single();
        return (node,edge);
    }

    // Links store rest lengths in XML. A pose transform normally preserves them.
    internal static bool ResizeLinks(Model model, Dictionary<Element,V> before)
    {
        var changes = new List<(Element Link,float Length)>();
        var nodes = before.Keys.ToDictionary(n => n.Name);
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
