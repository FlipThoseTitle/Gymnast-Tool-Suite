namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal Part XmlTarget()
    {
        if (part.Primitive == null) return part;
        var target = model.Parts.LastOrDefault(p => p.Primitive == null);
        if (target == null) model.Parts.Add(target = new());
        return target;
    }

    internal Part AddPrimitive(Element block)
    {
        var layer = new Part { Name = block.Name, Items = [block] };
        model.Parts.Add(layer);
        return layer;
    }

    internal void Create(string command, V? location = null, V right = default, V up = default, Element[]? components = null)
    {
        var mode = command switch
        {
            "Connect All Edges" or "Connect All Muscles" => ConnectionMode.All,
            "Generate Skeleton Muscles" => ConnectionMode.Skeleton,
            _ => ConnectionMode.Chain
        };
        string type = command switch
        {
            "Create Edges" or "Connect All Edges" => "Edge",
            "Connect All Muscles" or "Generate Skeleton Muscles" => "Muscle",
            "Create Center of Mass" => "CenterOfMass",
            _ => command[7..]
        };
        chain.Clear();
        if (type is "Cube" or "Trapezoid" && location is V center)
        {
            Record();
            if (scene.Ground) center.Y = Math.Max(15,center.Y);
            var block = Blocks.Create(Model.Unique(model.Index().Keys.ToHashSet(),type+"-"),center,type);
            var layer = AddPrimitive(block);
            PlaceBlock(model,block);
            tool = "Select";
            SetActive(model,layer,block);
            Refresh();
            return;
        }
        var nodes = components ?? (mode == ConnectionMode.Skeleton ? part.Nodes.Where(e => e.Type == "Node").ToArray()
            : type is "Edge" or "Muscle" ? selected.Where(e => e.Type == "Node").ToArray()
            : model.Items.Where(e => selected.Contains(e) && (e.Type == "Node" ||
                type == "CenterOfMass" && e.Type == "MacroNode")).ToArray());
        if (type == "CenterOfMass" && part.Items.FirstOrDefault(e => e.Type == type) is { } existing)
        {
            show.Add("Center of Mass");
            tool = "Select";
            if (nodes.Length == 0) Activate(model,part,existing);
            else
            {
                Record();
                existing.SetChildren(nodes);
                SetActive(model,part,existing);
                Refresh();
            }
            return;
        }
        if (mode == ConnectionMode.All && nodes.Length < 2)
            throw new InvalidDataException("Select at least two nodes to connect all pairs.");
        var links = selected.Where(e => e.Type is "Edge" or "Muscle").ToArray();
        bool connect = type switch
        {
            "Edge" or "Muscle" => mode == ConnectionMode.Skeleton || nodes.Length >= 2,
            "Triangle" => nodes.Length >= 3,
            "Capsule" => links.Length > 0 || nodes.Length == 2,
            "MacroNode" or "CenterOfMass" or "Tetrahedron" => nodes.Length > 0,
            _ => false
        };
        bool fit = type == "Tetrahedron" && connect;
        if (fit && !model.CanChangeType(nodes.ToHashSet()))
            throw new InvalidDataException("Attached nodes and their anchors cannot be converted to MacroNodes.");
        if (!connect && location == null)
        {
            tool = type is "Cube" or "Trapezoid" ? type : command;
            cameras[0].Focus();
            return;
        }

        var origin = location.GetValueOrDefault();
        if (scene.Ground) origin.Y = Math.Max(type == "Capsule" ? 4 : 0, origin.Y);
        var created = Creation.Build(model, type, connect ? nodes : [], links, origin, right, up, mode, scene.Ground);
        tool = "Select";
        show.Add(type switch { "Edge" => "Edges", "Muscle" => "Muscles",
            "CenterOfMass" => "Center of Mass", "Triangle" or "Capsule" => type, _ => "Nodes" });
        if (created.Count == 0) { Draw(); return; }
        Record();
        selectedSections.Clear(); selectedSources.Clear(); modelSelected = false; joint = null;
        part = XmlTarget();
        part.Items.AddRange(created);
        if (fit)
        {
            var corners = created.Where(e => e.Type == "Node").ToArray();
            foreach (var node in nodes) node.ChangeNodeType("MacroNode", corners);
        }
        if (created.Any(e => e.Type == "Node")) show.Add("Nodes");
        if (type == "Tetrahedron") show.Add("Edges");
        string selectType = type == "Tetrahedron" ? "Node" : type;
        selected = fit ? [.. nodes] : [.. created.Where(e => e.Type == selectType)];
        if (type == "MacroNode") model.Apply();
        Refresh();
    }
}
