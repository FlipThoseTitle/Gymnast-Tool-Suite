using System.Xml;

namespace Gymnast_Tool_Suite.Core;

internal sealed class ImportNames
{
    readonly HashSet<string> taken;
    readonly Dictionary<string, Element> first = [];
    readonly Dictionary<string, Queue<string>> suggestions = [];
    readonly List<string> replacements = [];
    readonly Part source;
    public List<Element> Conflicts { get; } = [];

    public ImportNames(Model destination, Part source)
    {
        this.source = source;
        taken = destination.Items.Select(e => e.Name).ToHashSet();
        foreach (var item in source.Items)
        {
            first.TryAdd(item.Name, item);
            if (!taken.Add(item.Name)) Conflicts.Add(item);
        }
    }

    public int Index => replacements.Count;
    public Element Current => Conflicts[Index];

    public string Suggest()
    {
        string type = Current.Type.Length > 0 ? Current.Type : "Element";
        string prefix = XmlConvert.EncodeLocalName(type) + "-";
        if (suggestions.TryGetValue(prefix, out var options))
        {
            while (options.TryPeek(out var candidate) && taken.Contains(candidate)) options.Dequeue();
            if (options.Count > 0) return options.Peek();
        }

        // Shuffle a small pool even when there is only one conflict.
        int count = Math.Max(3, Conflicts.Count(e => e.Type == Current.Type));
        var free = new string[count];
        for (int i = 1, j = 0; j < count; i++)
            if (!taken.Contains(prefix + i)) free[j++] = prefix + i;
        Random.Shared.Shuffle(free);
        suggestions[prefix] = new(free);
        return free[0];
    }

    public string? Choose(string name)
    {
        if (name.Length == 0) return "Enter a new name.";
        if (taken.Contains(name)) return "That name is already in use.";
        try { XmlConvert.VerifyNCName(name); }
        catch (XmlException) { return "Use a valid XML name, such as Edge-12."; }
        taken.Add(name);
        replacements.Add(name);
        return null;
    }

    public void Apply()
    {
        if (Index != Conflicts.Count) throw new InvalidOperationException("Unresolved names.");
        for (int i = 0; i < Index; i++) Conflicts[i].Name = replacements[i];

        // Ambiguous references within one XML file keep targeting the first occurrence.
        var map = first.Where(pair => pair.Key != pair.Value.Name)
            .ToDictionary(pair => pair.Key, pair => pair.Value.Name);
        foreach (var item in source.Items) item.Remap(map);
    }
}
