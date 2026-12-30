namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal bool modelSelected;
    void SelectModel(Model m)
    {
        Stop(); selected.Clear(); joint = null; chain.Clear();
        model = m; part = m.Parts[0]; modelSelected = true;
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
        Activate(next, next.Parts[0]);
    }
    internal void SelectGroup(Model m, IEnumerable<Element> items, bool extend = false)
    {
        if (!extend || model != m) selected.Clear();
        modelSelected = false; chain.Clear(); joint = null; model = m;
        selected.UnionWith(items);
        if (selected.LastOrDefault() is { } last) part = m.Parts.First(p => p.Items.Contains(last));
        else if (!m.Parts.Contains(part)) part = m.Parts[0];
        RefreshPanels(false);
    }
    internal void SelectChildren(Model m, Element? com)
    {
        var map = m.Index();
        var children = com == null ? map.Values.Where(n => n.Type == "Node") :
            com.A.Where(a => a.Key.StartsWith("ChildNode", StringComparison.Ordinal))
                 .Select(a => map.GetValueOrDefault(a.Value)).OfType<Element>().Where(n => n.Point && n != com);
        SelectGroup(m, children);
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
            Add("Select model", () => SelectModel(m));
            Add("Select all elements", () => SelectGroup(m, m.Items));
            Add("Merge into model…", () => { FocusTarget(); Run("Merge into model…"); });
            menu.Items.Add(new Separator());
            Add("Delete model", () => DeleteModel(m));
        }
        else if (!sceneMenu && item == null)
        {
            Add("Select source", FocusTarget);
            Add("Select all elements", () => SelectGroup(m, source.Items));
            Add("Add to timeline", () => { FocusTarget(); Layer(source); });
            Add("Import animation…", () => { FocusTarget(); Run("Animation…"); });
            Add("Export source XML…", () => { FocusTarget(); Run("Active XML only"); });
        }
        else
        {
            if (item != null || selected.Count > 0)
            {
                if (item?.Type == "CenterOfMass") Add("Select child nodes", () => SelectChildren(m, item));
                foreach (string name in new[] { "Cut", "Copy", "Duplicate", "Delete" })
                    Add(name, () => { FocusTarget(); Run(name); });
                menu.Items.Add(new Separator());
            }
            if (clipboard.Count > 0) Add("Paste", () => { FocusTarget(); Run("Paste"); });
            Add("Select all", () => SelectGroup(m, m.Items.Where(Allows)));
            Add("Frame all", Fit);
        }
        return menu;
    }
}
