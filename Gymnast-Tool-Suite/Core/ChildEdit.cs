namespace Gymnast_Tool_Suite.Core;

// Stage edits until the picker is confirmed. Each macro keeps its own child order.
internal sealed class ChildEdit
{
    readonly Dictionary<Element, List<Element>> groups = [];
    readonly Dictionary<Element, int> counts = [];
    internal int Count => groups.Count;
    internal bool Centers => groups.Keys.First().Type == "CenterOfMass";
    internal string Label => groups.Keys.First().Name;
    internal int Selected => counts.Count;
    internal int Uses(Element node) => counts.GetValueOrDefault(node);

    public ChildEdit(Model model, IEnumerable<Element> macros)
    {
        var index = model.Index();
        foreach (var macro in macros)
        {
            List<Element> children = [];
            for (int i = 1; i <= macro.F("NodesCount"); i++)
            {
                string name = macro["ChildNode" + i];
                if (!index.TryGetValue(name, out var child) || !macro.AcceptsChild(child) || children.Contains(child))
                    throw new InvalidDataException($"Cannot edit {macro.Name} because {name} is missing, repeated or invalid.");
                children.Add(child);
                counts[child] = Uses(child) + 1;
            }
            groups.Add(macro, children);
        }
    }

    internal void Toggle(Element node)
    {
        if (Uses(node) == Count)
        {
            foreach (var list in groups.Values) list.Remove(node);
            counts.Remove(node);
        }
        else
        {
            foreach (var list in groups.Values)
                if (!list.Contains(node)) list.Add(node);
            counts[node] = Count;
        }
    }

    // Leave authored weights intact if the membership did not change.
    internal void Apply(Action record)
    {
        bool recorded = false;
        foreach (var (macro, children) in groups)
        {
            if (macro.F("NodesCount") == children.Count &&
                Enumerable.Range(1, children.Count).All(i => children.Any(n => n.Name == macro["ChildNode" + i]))) continue;
            if (!recorded) record();
            recorded = true;
            macro.SetChildren(children.ToArray());
        }
    }
}
