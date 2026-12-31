namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly HashSet<object> folded = [], searchFolded = [];
    Element? revealed;
    object? rangeAnchor;
    // A section shortcut covers the full group even while search limits the visible rows.
    internal readonly HashSet<(Part Source, string Section)> selectedSections = [];

    // Build the range in display order, ending with the clicked row even when selecting upwards.
    List<T> RowRange<T>(List<T> rows, T target, KeyModifiers modifiers) where T : notnull
    {
        if (modifiers.HasFlag(KeyModifiers.Shift) && rangeAnchor is T anchor && rows.IndexOf(anchor) is int start && start >= 0)
        {
            int end = rows.IndexOf(target);
            var range = rows.GetRange(Math.Min(start, end), Math.Abs(start - end) + 1);
            if (start > end) range.Reverse();
            return range;
        }
        rangeAnchor = target;
        return [target];
    }

    void SelectSourceRows(Model m, Part target, List<Part> rows, KeyModifiers modifiers)
    {
        var before = CaptureSelection();
        var range = RowRange(rows, target, modifiers);
        if (model != m || !modifiers.HasFlag(KeyModifiers.Control)) selectedSources.Clear();
        if (range.Count == 1 && !modifiers.HasFlag(KeyModifiers.Shift) && selectedSources.Contains(target))
            selectedSources.Remove(target);
        else selectedSources.UnionWith(range);
        selectedSections.Clear();
        selected.Clear(); chain.Clear(); joint = null; modelSelected = false;
        model = m;
        part = selectedSources.Contains(target) ? target : selectedSources.LastOrDefault() ?? target;
        if (selectedSources.Count == 1 && part.Primitive is { } primitive) selected.Add(primitive);
        RememberSelection(before);
        RefreshPanels(false);
    }
    readonly Dictionary<object, (Button row, IBrush normal)> visibleRows = [];
    static readonly IBrush selectedRow = Brush.Parse("#B5D1FA"), focusedRow = Brush.Parse("#98BEF2"),
        focusedBorder = Brush.Parse("#214E91"), rowLine = Brush.Parse("#E6E8ED"), activePart = Brush.Parse("#E3EEFD");
    static readonly Geometry eye = Geometry.Parse(
        "M1 8 Q8 -3 15 8 Q8 19 1 8 Z M6 8 A2 2 0 1 0 10 8 A2 2 0 1 0 6 8");
    static readonly Geometry eyeOff = Geometry.Parse(
        "M2 1 L15 15 M4 5 Q2 6 1 8 Q5 14 11 12 M6 3 Q11 2 15 8 L13 10 M6 7 A2 2 0 0 0 9 10");

    Button UnhideButton(string label, bool all, IEnumerable<Element> elements)
    {
        var button = new Button
        {
            Width = all ? 22 : 16, Height = 18, MinHeight = 0, Padding = new(0), BorderThickness = new(0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Content = new Avalonia.Controls.Shapes.Path
            {
                Width = 16, Height = 16, Data = all ? eye : eyeOff,
                Stroke = all ? Brush.Parse("#144B83") : Brush.Parse("#545E70"), StrokeThickness = 1.5
            }
        };
        Hints.Set(button,label);
        Avalonia.Automation.AutomationProperties.SetName(button, label);
        button.Click += (_, e) =>
        {
            e.Handled = true;
            Record();
            foreach (var item in elements) item["Visible"] = "1";
            RefreshPanels(true, reveal: false);
        };
        return button;
    }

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
    void HierarchyActions(ContextMenu menu)
    {
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        foreach (bool collapse in new[] { true, false })
        {
            var entry = new MenuItem { Header = collapse ? "Collapse All" : "Uncollapse All" };
            entry.Click += (_, _) =>
            {
                bool filtering = !string.IsNullOrWhiteSpace(Search.Text);
                var rows = filtering ? searchFolded : folded;
                rows.Clear();
                if (!filtering) expanded.Clear();
                foreach (var m in scene.Models)
                {
                    if (collapse) rows.Add(m);
                    foreach (var p in m.Parts)
                    {
                        if (collapse) rows.Add(p);
                        foreach (var section in p.Items.Select(e => e.Section).Distinct())
                        {
                            if (filtering && collapse) rows.Add((p, section));
                            if (!filtering && !collapse) expanded.Add((p, section));
                        }
                    }
                }
                Hierarchy(false);
            };
            menu.Items.Add(entry);
        }
    }

    void Hierarchy(bool reveal = true, bool selectionOnly = false)
    {
        var focus = selected.LastOrDefault();
        object targetKey = modelSelected ? model : (object?)focus ?? part;
        if (selectionOnly && visibleRows.TryGetValue(targetKey, out var current))
        {
            foreach (var (key, (row, normal)) in visibleRows)
            {
                bool active = key == targetKey && key is not Part || key is Part source && selectedSources.Contains(source) || key is Element element && selected.Contains(element)
                    || key is IGrouping<string, Element> section && section.All(selected.Contains);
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
        Button Row(int level, string text, string suffix, Action click, bool active = false, object? key = null, bool? collapsed = null, Action<bool>? toggle = null, IEnumerable<Element>? scope = null)
        {
            bool arrow = false, recursive = false;
            var b = Btn("", () =>
            {
                if (arrow && toggle != null) toggle(recursive);
                else click();
                arrow = recursive = false;
            });
            if (toggle != null)
                b.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    arrow = e.GetPosition(b).X < 23 + level * 13;
                    recursive = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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
                var glyph = new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(closed ? "M1 0L9 5L1 10Z" : "M0 1L10 1L5 9Z"),
                    Fill = Brush.Parse("#293443"),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Center
                };
                g.Children.Add(glyph);
            }
            var badge = new TextBlock { Text = suffix, Foreground = Brush.Parse("#36415A"), Margin = new(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(badge, 1); g.Children.Add(name); g.Children.Add(badge); b.Content = g;
            b.Classes.Set("selectedRow", active); Hints.Set(b,string.IsNullOrWhiteSpace(suffix) ? text : $"{text} ({suffix})",
                level == 0 ? "Click to select the model. Right-click for model actions." :
                "Click to select. Hold Ctrl to pick several rows or Shift to select a range.");
            if (key is Element item && item.F("Visible", 1) == 0)
            {
                name.Foreground = badge.Foreground = Brush.Parse("#505B6B");
                name.FontStyle = FontStyle.Italic;
                Hints.Set(b,$"{text} (hidden)","Click the eye to show this object again.");
                g.Children.Add(UnhideButton($"Show {item.Name}", false, [item]));
            }
            else if (scope != null)
            {
                var hidden = scope.Where(x => x.F("Visible", 1) == 0).ToArray();
                if (hidden.Length > 0)
                {
                    var showAll = UnhideButton($"Show all hidden elements in {text} ({hidden.Length})", true, hidden);
                    g.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
                    Grid.SetColumn(showAll, 2);
                    showAll.Margin = new(4, 0, 0, 0);
                    g.Children.Add(showAll);
                }
            }
            if (level <= 1 || active) b.FontWeight = FontWeight.SemiBold;
            Tree.Children.Add(b); return b;
        }
        var collapsedRows = filtering ? searchFolded : folded;
        void SetCollapsed(object key, bool collapse)
        {
            if (!filtering && key is ValueTuple<Part, string> section)
            {
                if (collapse) expanded.Remove(section); else expanded.Add(section);
            }
            else if (collapse) collapsedRows.Add(key);
            else collapsedRows.Remove(key);
        }
        void Toggle(object key, bool recursive)
        {
            bool collapse = !collapsedRows.Contains(key);
            SetCollapsed(key, collapse);
            if (recursive)
            {
                IEnumerable<Part> sources = key is Model branch ? branch.Parts : [(Part)key];
                foreach (var source in sources)
                {
                    SetCollapsed(source, collapse);
                    foreach (var section in source.Items.Select(e => e.Section).Distinct())
                        SetCollapsed((source, section), collapse);
                }
            }
            Hierarchy(false);
        }
        Button? target = null;
        foreach (var m in scene.Models)
        {
            if (filtering && !m.Items.Any(Matches)) continue;
            bool closed = collapsedRows.Contains(m);
            int sources = m.Parts.Count(p => !p.IsPlaceholder);
            var root = Row(0, m.Name, sources == 0 ? "" : sources + (sources == 1 ? " source" : " sources"), () => SelectModel(m), m == model && modelSelected, m, sources == 0 ? null : closed, sources == 0 ? null : shift => Toggle(m, shift), m.Items);
            root.ContextRequested += (_, e) => { e.Handled = true; Actions(m, m.Parts[0], root: true).Open(root); };
            if (m == model && modelSelected) target = root;
            if (closed) continue;
            List<Part> sourceRows = [];
            List<(Part, string)> sectionRows = [];
            Dictionary<(Part, string), IEnumerable<Element>> sectionItems = [];
            List<Element> elementRows = [];
            foreach (var p in m.Parts)
            {
                if (p.IsPlaceholder || filtering && !p.Items.Any(Matches)) continue;
                bool hidden = collapsedRows.Contains(p);
                sourceRows.Add(p);
                KeyModifiers sourceModifiers = default;
                var b = Row(1, p.Name, p.Layer ? "◆ Layer" : "", () => SelectSourceRows(m, p, sourceRows, sourceModifiers), selectedSources.Contains(p) || p.Primitive is { } primitiveRow && selected.Contains(primitiveRow), p,
                    p.Primitive == null ? hidden : null, p.Primitive == null ? shift => Toggle(p, shift) : null, p.Items);
                b.AddHandler(PointerPressedEvent, (_, e) => sourceModifiers = e.KeyModifiers, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                b.ContextRequested += (_, e) => { e.Handled = true; Actions(m, p).Open(b); };
                if (p == part && selectedSources.Contains(p)) target = b;
                if (p == part && focus != null) { b.Classes.Add("sourceRow"); b.Background = activePart; b.FontWeight = FontWeight.SemiBold; }
                Hints.Set(b,$"{p.Name} in {m.Name}",p.Primitive == null
                    ? "Drag this row to the timeline to animate it. Right-click for more options."
                    : "Drag this row to the timeline to include the shape when baking motion. Turn off Fixed to let it move.");
                b.AddHandler(PointerReleasedEvent, (_, e) =>
                {
                    if (new Rect(Roll.Bounds.Size).Contains(e.GetPosition(Roll))) { Layer(p); Activate(m, p); }
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                if (hidden || p.Primitive != null) continue;
                foreach (var group in p.Items.Where(Matches).GroupBy(x => x.Section))
                {
                    var key = (p, group.Key); bool open = filtering ? !searchFolded.Contains(key) : expanded.Contains(key);
                    sectionRows.Add(key);
                    sectionItems[key] = group;
                    KeyModifiers sectionModifiers = default;
                    void SelectSection()
                    {
                        var before = CaptureSelection();
                        var range = RowRange(sectionRows, key, sectionModifiers);
                        var items = range.SelectMany(k => sectionItems[k]).ToArray();
                        bool ctrl = sectionModifiers.HasFlag(KeyModifiers.Control);
                        if (!ctrl || m != model) selectedSections.Clear();
                        if (ctrl && range.Count == 1 && items.All(selected.Contains))
                        {
                            selectedSections.Remove(key);
                            selected.ExceptWith(items);
                            items = [];
                        }
                        else selectedSections.UnionWith(range);
                        revealed = items.LastOrDefault() ?? selected.LastOrDefault();
                        SelectGroup(m, items, ctrl, sections: true);
                        RememberSelection(before);
                    }
                    var section = Row(2, group.Key, group.Count().ToString(), SelectSection,
                        group.All(selected.Contains), group, !open, _ => { SetCollapsed(key, open); Hierarchy(false); },
                        filtering ? p.Items.Where(item => item.Section == group.Key) : group);
                    section.AddHandler(PointerPressedEvent, (_, e) => sectionModifiers = e.KeyModifiers, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                    section.ContextRequested += (_, e) =>
                    {
                        e.Handled = true;
                        var menu = new ContextMenu();
                        var all = new MenuItem { Header = "Select " + group.Key };
                        all.Click += (_, _) => { sectionModifiers = default; SelectSection(); };
                        var delete = new MenuItem { Header = "Delete " + group.Key };
                        delete.Click += (_, _) => { SelectGroup(m, group); Run("Delete"); };
                        menu.Items.Add(all); menu.Items.Add(delete); HierarchyActions(menu); menu.Open(section);
                    };
                    if (!open) continue;
                    foreach (var item in group)
                    {
                        elementRows.Add(item);
                        KeyModifiers modifiers = default;
                        Point? secondPress = null;
                        Element[]? beforeRange = null;
                        var row = Row(3, item.Name, item.Type, () =>
                        {
                            if (secondPress != null) SelectChildren(m, item, keep: modifiers.HasFlag(KeyModifiers.Shift) ? beforeRange : null);
                            else
                            {
                                var range = RowRange(elementRows, item, modifiers);
                                bool ctrl = modifiers.HasFlag(KeyModifiers.Control);
                                if (modifiers.HasFlag(KeyModifiers.Shift)) SelectGroup(m, range, ctrl);
                                else Activate(m, p, item, ctrl);
                            }
                            secondPress = null;
                        }, selected.Contains(item), item);
                        row.ContextRequested += (_, e) => { e.Handled = true; Actions(m, p, item).Open(row); };
                        row.AddHandler(PointerPressedEvent, (_, e) =>
                        {
                            modifiers = e.KeyModifiers;
                            if (item.Type != "CenterOfMass") return;
                            // The first Shift-click selects a range. A double-click adds
                            // just the center and its children to the original selection.
                            if (e.ClickCount == 1)
                                beforeRange = modifiers.HasFlag(KeyModifiers.Shift) && model == m ? selected.ToArray() : null;
                            secondPress = (modifiers is KeyModifiers.None or KeyModifiers.Shift) && e.ClickCount == 2 && e.GetCurrentPoint(row).Properties.IsLeftButtonPressed
                                ? e.GetPosition(row) : null;
                        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                        if (item.Type == "CenterOfMass")
                        {
                            void CheckMotion(object? sender, PointerEventArgs e)
                            {
                                if (secondPress is Point start && ((Vector)(e.GetPosition(row) - start)).Length >= 3) secondPress = null;
                            }
                            row.AddHandler(PointerMovedEvent, CheckMotion, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                            row.AddHandler(PointerReleasedEvent, CheckMotion, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                        }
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
