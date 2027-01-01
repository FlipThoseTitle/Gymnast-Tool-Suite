namespace Gymnast_Tool_Suite.Views;

// A skin may live in a different XML from its rig. Resolve references within
// one model only, including chains of attachments loaded in any order.
internal sealed class AutoPreviewGeometry
{
    internal readonly List<Element> Figures = [], Edges = [], Nodes = [];

    internal AutoPreviewGeometry(Model model,Part source,bool capsules,bool triangles)
    {
        var layers = new HashSet<Part> { source };
        var names = source.Items.Select(e=>e.Name).ToHashSet();
        bool DependsOnRig(Part layer) => layer.Anchor != null && names.Contains(layer.Anchor) ||
            layer.Items.Any(e=>e.A.Any(a=>Element.Reference(a.Key) && names.Contains(a.Value)));
        bool changed;
        do
        {
            changed = false;
            foreach (var layer in model.Parts)
            {
                if (layers.Contains(layer) || layer.Primitive != null || !DependsOnRig(layer)) continue;
                layers.Add(layer);
                names.UnionWith(layer.Items.Select(e=>e.Name));
                changed = true;
            }
        } while (changed);

        var index = model.Index();
        var coveredPoints = new HashSet<string>();
        var coveredLinks = new HashSet<(string,string)>();
        bool Point(string name) => index.TryGetValue(name,out var node) && node.Point;
        void Cover(string a,string b)
        {
            coveredPoints.Add(a);
            coveredPoints.Add(b);
            // The same pair may have separate muscle and edge names.
            coveredLinks.Add(string.CompareOrdinal(a,b)<0 ? (a,b) : (b,a));
        }
        foreach (var layer in layers)
        foreach (var item in layer.Items)
        {
            if (item.F("Visible",1)==0) continue;
            switch (item.Type)
            {
                case "Capsule" when capsules && index.TryGetValue(item["Edge"],out var link):
                    if (!Point(link["End1"]) || !Point(link["End2"]) ||
                        item.F("Radius1",3)<=0 && item.F("Radius2",item.F("Radius1",3))<=0) break;
                    Figures.Add(item);
                    Cover(link["End1"],link["End2"]);
                    break;
                case "Triangle" when triangles:
                    string a=item["Node1"], b=item["Node2"], c=item["Node3"];
                    if (!Point(a) || !Point(b) || !Point(c) || a==b || b==c || a==c) break;
                    Figures.Add(item);
                    Cover(a,b); Cover(b,c); Cover(c,a);
                    break;
                case "Node" or "MacroNode": Nodes.Add(item); break;
                case "Edge": Edges.Add(item); break;
            }
        }
        // A figure driven through a MacroNode also uses the points and
        // internal links of that control's frame (e.g. the runner's head).
        var pending = new Queue<string>(coveredPoints);
        var visited = new HashSet<string>();
        while (pending.TryDequeue(out var name))
        {
            if (!visited.Add(name) || index[name] is not { Type: "MacroNode" } macro) continue;
            var children = macro.A.Where(p=>p.Key.StartsWith("ChildNode",StringComparison.Ordinal)
                && Point(p.Value)).Select(p=>p.Value).ToArray();
            for (int i=0;i<children.Length;i++)
            {
                pending.Enqueue(children[i]);
                Cover(name,children[i]);
                for (int j=0;j<i;j++) Cover(children[i],children[j]);
            }
        }
        Nodes.RemoveAll(n=>coveredPoints.Contains(n.Name));
        Edges.RemoveAll(e=>coveredLinks.Contains(MusclePlan.Endpoints(e)));
    }
}
