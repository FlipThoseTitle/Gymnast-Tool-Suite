namespace Gymnast_Tool_Suite.Views;

// Selection order determines the path for Create Edges. A removed and
// reselected joint must go to the end, even when its old slot is free.
internal sealed class ElementSelection : IReadOnlyCollection<Element>
{
    readonly OrderedDictionary<Element, byte> items = new();
    public int Count => items.Count;
    public bool Contains(Element item) => items.ContainsKey(item);
    public bool Add(Element item) => items.TryAdd(item, 0);
    public void Remove(Element item) => items.Remove(item);
    public void Clear() => items.Clear();
    public void UnionWith(IEnumerable<Element> source)
    {
        foreach (var item in source) Add(item);
    }
    public void ExceptWith(IEnumerable<Element> source)
    {
        foreach (var item in source) Remove(item);
    }
    public IEnumerator<Element> GetEnumerator() => items.Keys.GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

public partial class MainView
{
    internal bool modelSelected;
    internal readonly HashSet<Part> selectedSources = [];
    void DeleteSource(Model m, Part source)
    {
        int index = m.Parts.IndexOf(source);
        if (index < 0 || source.IsPlaceholder) return;
        Record();
        HashSet<Part> removing = selectedSources.Contains(source) ? selectedSources : [source];
        RemoveElements(m, removing.SelectMany(p => p.Items));
        m.Parts.RemoveAll(removing.Contains);
        if (m.Parts.Count == 0) m.Parts.Add(new());
        folded.ExceptWith(removing);
        expanded.RemoveWhere(pair => removing.Contains(pair.Item1));
        visibleRows.Clear(); interval.Clear(); chain.Clear(); ClearTrails();
        foreach (var camera in cameras) camera.ResetGhosts();
        m.Apply(); ResetPhysics();
        SetActive(m, m.Parts[Math.Min(index, m.Parts.Count - 1)]);
    }
    void SelectModel(Model m)
    {
        var before = CaptureSelection();
        Stop(); selectedSections.Clear(); selected.Clear(); joint = null; chain.Clear();
        model = m; part = m.Parts[0]; selectedSources.Clear(); modelSelected = true;
        RememberSelection(before);
        RefreshPanels(false);
    }
    void DeleteModel(Model m)
    {
        int index = scene.Models.IndexOf(m);
        if (index < 0) return;
        Record(); visibleRows.Clear(); scene.Models.RemoveAt(index);
        if (scene.Models.Count == 0) scene.Models.Add(new());
        folded.Remove(m);
        foreach (var source in m.Parts) { folded.Remove(source); expanded.RemoveWhere(pair => pair.Item1 == source); }
        interval.Clear(); chain.Clear(); ClearTrails();
        foreach (var camera in cameras) camera.ResetGhosts();
        var next = m == model ? scene.Models[Math.Min(index, scene.Models.Count - 1)] : model;
        ResetPhysics(); SetActive(next, next.Parts[0]);
    }
    internal void SelectGroup(Model m, IEnumerable<Element> items, bool extend = false, bool sections = false, string? previousFilter = null)
    {
        var before = sections ? null : CaptureSelection();
        if (before != null && previousFilter != null) before = before with { ModelFilter = previousFilter };
        if (!sections) selectedSections.Clear();
        if (!extend || model != m) selected.Clear();
        selectedSources.Clear(); modelSelected = false; chain.Clear(); joint = null; model = m;
        selected.UnionWith(items);
        if (selected.LastOrDefault() is { } last) part = m.Parts.First(p => p.Items.Contains(last));
        else if (!m.Parts.Contains(part)) part = m.Parts[0];
        if (before != null) RememberSelection(before);
        RefreshPanels(false);
    }
    internal void SelectChildren(Model m, Element? com, bool includeCenter = true, Element[]? keep = null)
    {
        var map = m.Index();
        var children = com == null ? map.Values.Where(n => n.Type == "Node") :
            com.A.Where(a => a.Key.StartsWith("ChildNode", StringComparison.Ordinal))
                 .Select(a => map.GetValueOrDefault(a.Value)).OfType<Element>().Where(n => n.Point && n != com);
        if (includeCenter && com != null) children = children.Where(n => n.F("Fixed") == 0).Append(com);
        SelectGroup(m, keep == null ? children : keep.Concat(children));
    }
    async void AddNameText(Model owner, Element[] items, bool prefix)
    {
        string title = prefix ? "Add Prefix" : "Add Suffix";
        var input = new TextBox { PlaceholderText = prefix ? "Prefix" : "Suffix" };
        string message = $"Apply to {items.Length} selected elements.";
        while (await Dialog(title, message, "Apply", input))
        {
            string text = input.Text?.Trim() ?? "";
            if (text.Length == 0) return;
            try
            {
                owner.RenameMany(items.ToDictionary(e => e, e => prefix ? text + e.Name : e.Name + text), Record);
                Refresh();
                return;
            }
            catch (Exception error) when (error is System.Xml.XmlException or InvalidDataException)
            {
                message = error.Message;
                input = new TextBox { Text = text };
            }
        }
    }

    internal ContextMenu Actions(Model m, Part source, Element? item = null, bool root = false, bool sceneMenu = false)
    {
        var menu = new ContextMenu();
        void Add(string title, Action action)
        {
            var entry = new MenuItem { Header = title };
            entry.Click += (_, _) => action(); menu.Items.Add(entry);
        }
        void FocusTarget()
        {
            if (item != null && !selected.Contains(item)) Activate(m, source, item);
            else if (item == null && !sceneMenu) Activate(m, source);
        }
        if (root)
        {
            Add("Select Model", () => SelectModel(m));
            Add("Select All Elements", () => SelectGroup(m, m.Items));
            Add("Add into Model…", () => { FocusTarget(); Run("Add into Model…"); });
            menu.Items.Add(new Separator());
            Add("Delete Model", () => DeleteModel(m));
        }
        else if (!sceneMenu && item == null)
        {
            Add("Select Source", () => Activate(m, source, selectSource: true));
            Add("Select All Elements", () => SelectGroup(m, source.Items));
            Add("Add to Timeline", () => { FocusTarget(); Layer(source); });
            if (source.Primitive == null)
            {
                Add("Import Animation…", () => { FocusTarget(); Run("Animation…"); });
                Add("Export Source XML…", () => { FocusTarget(); Run("Active XML Only"); });
            }
            menu.Items.Add(new Separator());
            Add(selectedSources.Contains(source) && selectedSources.Count > 1 ? "Delete Selected Sources" : "Delete Source", () => DeleteSource(m, source));
        }
        else
        {
            if (item != null || selected.Count > 0)
            {
                if (source.Primitive != null && !source.Layer)
                    Add("Add to Timeline", () => { FocusTarget(); Layer(source); });
                if (item?.Type == "CenterOfMass") Add("Select Child Nodes", () => SelectChildren(m, item, includeCenter: false));
                if (m == model && selected.Count > 1 && (item == null || selected.Contains(item)))
                {
                    var items = selected.ToArray();
                    Add("Add Prefix…", () => AddNameText(m, items, true));
                    Add("Add Suffix…", () => AddNameText(m, items, false));
                    menu.Items.Add(new Separator());
                }
                foreach (string name in new[] { "Cut", "Copy", "Duplicate", "Delete" })
                    Add(name, () => { FocusTarget(); Run(name); });
                menu.Items.Add(new Separator());
            }
            if (clipboard.Count > 0) Add("Paste", () => { FocusTarget(); Run("Paste"); });
            Add("Select All", () => SelectGroup(m, m.Items.Where(Allows)));
            Add("Frame All", Fit);
        }
        if (!sceneMenu) HierarchyActions(menu);
        return menu;
    }
}
