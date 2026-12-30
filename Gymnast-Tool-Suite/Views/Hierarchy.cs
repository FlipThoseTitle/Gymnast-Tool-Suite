namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly HashSet<object> folded = [];
    Element? revealed;
    readonly Dictionary<object, (Button row, IBrush normal)> visibleRows = [];
    static readonly IBrush selectedRow = Brush.Parse("#B5D1FA"), focusedRow = Brush.Parse("#98BEF2"),
        focusedBorder = Brush.Parse("#214E91"), rowLine = Brush.Parse("#E6E8ED"), activePart = Brush.Parse("#E3EEFD");
    void Reveal(Button target)
    {
        int index = Tree.Children.IndexOf(target);
        // Keep the row under the pointer for double-clicks and shift selection.
        if (index * 20 >= TreeScroll.Offset.Y && (index + 1) * 20 <= TreeScroll.Offset.Y + TreeScroll.Bounds.Height) return;
        TreeScroll.Offset = new Vector(0, Math.Max(0, index * 20 - Math.Floor(TreeScroll.Bounds.Height * .42 / 20) * 20));
        Dispatcher.UIThread.Post(() =>
        {
            if (!Tree.Children.Contains(target)) return;
            TreeScroll.Offset = new Vector(0, Math.Max(0, target.Bounds.Y - Math.Floor(TreeScroll.Bounds.Height * .42 / 20) * 20));
            target.BringIntoView();
        }, DispatcherPriority.Loaded);
    }
    void Hierarchy(bool reveal = true, bool selectionOnly = false)
    {
        var focus = selected.LastOrDefault();
        object targetKey = modelSelected ? model : (object?)focus ?? part;
        if (selectionOnly && visibleRows.TryGetValue(targetKey, out var current))
        {
            foreach (var (key, (row, normal)) in visibleRows)
            {
                bool active = key == targetKey || key is Element element && selected.Contains(element);
                bool last = key == focus;
                row.Background = last ? focusedRow : active ? selectedRow : key == part && focus != null ? activePart : normal;
                row.Classes.Set("selectedRow", active);
                row.Classes.Set("focusedRow", last);
                row.Classes.Set("sourceRow", key == part && focus != null);
                if (key is not Element) continue;
                row.FontWeight = active ? FontWeight.SemiBold : FontWeight.Normal;
                row.BorderThickness = last ? new(2, 1, 1, 1) : new(0, 0, 0, 1);
                row.BorderBrush = last ? focusedBorder : rowLine;
            }
            revealed = focus; Reveal(current.row); return;
        }
        visibleRows.Clear();
        bool follow = reveal && focus != null && focus != revealed;
        if (reveal) revealed = focus;
        if (follow)
        {
            folded.Remove(model); folded.Remove(part); expanded.Add((part, focus!.Section));
            if (!Matches(focus)) Search.Text = "";
        }
        if (reveal && !modelSelected && focus == null) folded.Remove(model);
        bool Matches(Element e) => string.IsNullOrWhiteSpace(Search.Text) || (e.Name + " " + e.Type).Contains(Search.Text.Trim(), StringComparison.OrdinalIgnoreCase);
        var filtering = !string.IsNullOrWhiteSpace(Search.Text);
        Tree.Children.Clear();
        Button Row(int level, string text, string suffix, Action click, bool active = false, object? key = null, bool? collapsed = null)
        {
            var b = Btn("", click);
            b.HorizontalAlignment = HorizontalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            b.Padding = new(5 + level * 13, 0, 6, 0); b.Height = 20;
            var g = new Grid { ColumnDefinitions = new("*,Auto") };
            b.BorderThickness = new(0,0,0,1);
            b.BorderBrush = Brush.Parse(level < 3 ? "#B9BFCA" : "#E6E8ED");
            var normal = Brush.Parse(level switch
            {
                0 => "#D4D9E3", 1 => "#EBEFF6", 2 => "#F2F3F5", _ => Tree.Children.Count % 2 == 0 ? "#FFFFFF" : "#F7F9FC"
            });
            if (key != null) visibleRows[key] = (b, normal);
            b.Background = active ? selectedRow : normal;
            var name = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            // Reserve the disclosure arrow column even for leaf rows.
            name.Margin = new(16, 0, 0, 0);
            if (collapsed is bool closed)
            {
                var arrow = new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(closed ? "M1 0L9 5L1 10Z" : "M0 1L10 1L5 9Z"),
                    Fill = Brush.Parse("#293443"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                g.Children.Add(arrow);
            }
            var badge = new TextBlock { Text = suffix, Foreground = Brush.Parse("#36415A"), Margin = new(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(badge, 1); g.Children.Add(name); g.Children.Add(badge); b.Content = g;
            b.Classes.Set("selectedRow", active); ToolTip.SetTip(b, text + "  " + suffix);
            if (level <= 1 || active) b.FontWeight = FontWeight.SemiBold;
            Tree.Children.Add(b); return b;
        }
        void Toggle(object key) { if (!folded.Add(key)) folded.Remove(key); Hierarchy(false); }
        Button? target = null;
        foreach (var m in scene.Models)
        {
            if (filtering && !m.Items.Any(Matches)) continue;
            bool closed = folded.Contains(m) && !filtering;
            bool foldModel = false;
            var root = Row(0, m.Name, m.Parts.Count + (m.Parts.Count == 1 ? " source" : " sources"), () => { if (foldModel) Toggle(m); else SelectModel(m); }, m == model && modelSelected, m, closed);
            root.AddHandler(PointerPressedEvent, (_, e) => foldModel = e.GetPosition(root).X < 23, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            root.ContextRequested += (_, e) => { e.Handled = true; Actions(m, m.Parts[0], root: true).Open(root); };
            if (m == model && modelSelected) target = root;
            if (closed) continue;
            foreach (var p in m.Parts)
            {
                if (filtering && !p.Items.Any(Matches)) continue;
                bool hidden = folded.Contains(p) && !filtering;
                bool arrow = false;
                var b = Row(1, p.Name, p.Layer ? "◆ Layer" : "", () => { if (arrow) Toggle(p); else { folded.Remove(p); Activate(m, p); } }, p == part && focus == null && !modelSelected, p, hidden);
                b.ContextRequested += (_, e) => { e.Handled = true; Actions(m, p).Open(b); };
                if (p == part && focus == null && !modelSelected) target = b;
                if (p == part && focus != null) { b.Classes.Add("sourceRow"); b.Background = activePart; b.FontWeight = FontWeight.SemiBold; }
                ToolTip.SetTip(b, m.Name + " / " + p.Name + "  ·  Drag to timeline");
                b.AddHandler(PointerPressedEvent, (_, e) => arrow = e.GetPosition(b).X < 36, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                b.AddHandler(PointerReleasedEvent, (_, e) =>
                {
                    if (new Rect(Roll.Bounds.Size).Contains(e.GetPosition(Roll))) { Layer(p); Activate(m, p); }
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                if (hidden) continue;
                foreach (var group in p.Items.Where(Matches).GroupBy(x => x.Section))
                {
                    var key = (p, group.Key); bool open = expanded.Contains(key) || filtering;
                    var section = Row(2, group.Key, group.Count().ToString(), () => { if (!expanded.Add(key)) expanded.Remove(key); Hierarchy(false); }, collapsed: !open);
                    section.ContextRequested += (_, e) =>
                    {
                        e.Handled = true;
                        var menu = new ContextMenu();
                        var all = new MenuItem { Header = "Select " + group.Key.ToLowerInvariant() };
                        all.Click += (_, _) => SelectGroup(m, group); menu.Items.Add(all); menu.Open(section);
                    };
                    if (!open) continue;
                    foreach (var item in group)
                    {
                        bool extend = false;
                        var row = Row(3, item.Name, item.Type, () => Activate(m, p, item, extend), selected.Contains(item), item);
                        row.ContextRequested += (_, e) => { e.Handled = true; Actions(m, p, item).Open(row); };
                        row.AddHandler(PointerPressedEvent, (_, e) =>
                        {
                            extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                            if (item.Type == "CenterOfMass" && e.ClickCount == 2 && e.GetCurrentPoint(row).Properties.IsLeftButtonPressed)
                            { e.Handled = true; SelectChildren(m, item); }
                        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                        if (item == focus)
                        {
                            target = row; row.Classes.Add("focusedRow"); row.BorderBrush = focusedBorder;
                            row.BorderThickness = new(2, 1, 1, 1); row.Background = focusedRow;
                        }
                    }
                }
            }
        }
        if (Tree.Children.Count == 0) Tree.Children.Add(new TextBlock { Text = "No matching items", Margin = new(8) });
        if (reveal && target != null) Reveal(target);
    }
}
