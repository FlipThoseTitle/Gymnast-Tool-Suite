namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly HashSet<(Part, string)> expanded = [];
    List<Element> clipboard = [];
    readonly Dictionary<string, TextBox> coordinates = [];

    static TextBlock Caption(string text, bool active = false)
    {
        var label = new TextBlock
        {
            Text = text, FontWeight = FontWeight.SemiBold, Padding = new(5, active ? 5 : 2),
            Margin = new(0, 0, 0, active ? 4 : 0),
            Foreground = Brush.Parse(active ? "#10274D" : "#141A21"),
            Background = Brush.Parse(active ? "#C6DCF7" : "#CBD0D6"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        ToolTip.SetTip(label, text);
        return label;
    }

    static string AttributeHelp(string key) => key switch
    {
        "Model" => "Scene model name. Each model has its own set of element names.",
        "Sources" => "Number of files and groups in this model.",
        "Edges" => "Number of edges and muscles in this model.",
        "Figures" => "Number of figures in this model, including triangles and capsules.",
        "Elements" => "Total number of nodes, links and figures in this model.",
        "Source" => "Name of this source group in the scene and timeline.",
        "Nodes" => "Number of points in this source, including derived nodes.",
        "Name" => "Unique element name in the model. Renaming updates references and animation keys.",
        "X" => "Horizontal position in centimeters.",
        "Y" => "Vertical position in centimeters. Positive values point up.",
        "Z" => "Depth in centimeters.",
        "Mass" => "Node mass in kilograms. Mass cannot be negative.",
        "Rank" => "Double-click a node to select connected nodes of increasing rank.",
        "Fixed" => "Locks this point in place. A fixed edge locks both endpoints.",
        "Visible" => "Show this element in the viewport. Press H to hide or show the selection.",
        "Collisible" => "Include this element in collision handling.",
        "Cloth" => "Simulate between animation tracks. Keys and interpolated spans control this point unless ragdoll is active.",
        "Attenuation" => "Fraction of cloth velocity lost per 60 Hz tick, from 0 to 1.",
        "Length" => "Rest length in centimeters, used by both edges and muscles during ragdoll.",
        "Tension" or "MinLength" or "MaxLength" => "Saved in XML. Vector's ragdoll solver uses Length for muscle constraints.",
        "NodesCount" => "Number of child nodes referenced by this element.",
        "End1" or "End2" => "Name of the node at this end of the connection.",
        "Node1" or "Node2" or "Node3" => "Name of the node at this triangle corner.",
        "Edge" => "Name of the edge that defines the capsule centerline.",
        "Radius1" or "Radius2" => "Radius in centimeters at this end of the capsule.",
        "Margin1" or "Margin2" => "Fraction of the edge from this endpoint toward the opposite end. A negative value extends the capsule.",
        _ when key.StartsWith("LCC") => "Weight of the matching child node. Negative weights are allowed. Another weight adjusts to keep the total at one.",
        _ when key.StartsWith("ChildNode") => "Name of a node referenced by the selected point.",
        _ => "XML attribute retained on export. Its behavior in the game is unknown."
    };

    // Keep a single pointer capture and one undo entry for the whole gesture.
    static void DragNumber(Control label, Func<double> read, Action<double> preview,
        Action finish, double step, double min = double.MinValue, double max = double.MaxValue,
        bool whole = false, Action? begin = null)
    {
        label.Cursor = new Cursor(StandardCursorType.SizeWestEast);
        IPointer? pointer = null;
        double start = 0, previous = 0, origin = 0, distance = 0;
        SliderAnchor? anchor = null;
        var normal = label.Cursor;
        bool changed = false;
        label.PointerPressed += (_, e) =>
        {
            if (pointer != null || !e.GetCurrentPoint(label).Properties.IsLeftButtonPressed) return;
            start = previous = read();
            if (!double.IsFinite(start)) return;
            origin = e.GetPosition(null).X;
            distance = 0;
            if (e.Pointer.Type == PointerType.Mouse)
                anchor = SliderAnchor.TryStart(label, e.GetPosition(label));
            changed = false;
            pointer = e.Pointer;
            pointer.Capture(label);
            e.Handled = true;
        };
        label.PointerMoved += (_, e) =>
        {
            if (e.Pointer != pointer) return;
            if (anchor != null)
            {
                distance += anchor.TakeMovement();
                if (distance != 0 && label.Cursor == normal) label.Cursor = new Cursor(StandardCursorType.None);
            }
            double delta = anchor == null ? e.GetPosition(null).X - origin : distance;
            if (!changed && Math.Abs(delta) < 2) return;
            double scale = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? .1 : 1;
            double value = start + delta * step * scale;
            value = Math.Clamp(whole ? Math.Round(value) : value, min, max);
            if (value == previous) return;
            if (!changed) begin?.Invoke();
            changed = true;
            previous = value;
            preview(value);
            e.Handled = true;
        };
        void End()
        {
            if (pointer == null) return;
            pointer = null;
            if (anchor != null)
            {
                anchor.Dispose();
                anchor = null;
                label.Cursor = normal;
            }
            if (changed) finish();
        }
        label.PointerReleased += (_, e) =>
        {
            if (e.Pointer != pointer) return;
            End();
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        label.PointerCaptureLost += (_, _) => End();
    }

    internal void Inspect()
    {
        coordinates.Clear();
        Fields.Children.Clear();
        var current = selected.LastOrDefault();
        var masses = new NodeMass(selected);
        bool shared = selected.Count > 1 && masses.Count > 0;
        var source = part;
        var owner = model;
        if (modelSelected) Fields.Children.Add(Caption(owner.Name + "   ·   Model", true));
        else if (current != null)
        {
            var prefix = selected.Count > 1 ? selected.Count + " selected · Editing " : "";
            Fields.Children.Add(Caption(prefix + current.Name + "   ·   " + current.Type, true));
        }

        void Field(string key, string text, Action<string>? set, string? title = null)
        {
            bool mass = key == "Mass";
            bool axis = key is "X" or "Y" or "Z";
            var grid = new Grid { ColumnDefinitions = new("108,*") };
            var label = new Border
            {
                BorderThickness = new(0, 0, 0, 1), BorderBrush = Brush.Parse("#B5BAC2"),
                Background = Brush.Parse("#F6F7F9"),
                Child = new TextBlock { Text = title ?? key, Foreground = Brushes.Black,
                    Margin = new(5, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
            };
            var editor = new TextBox
            {
                Text = text, IsReadOnly = set == null, BorderBrush = Brush.Parse("#B5BAC2"),
                Background = set == null ? Brush.Parse("#E9EBEE") : Brushes.White,
                Foreground = set == null ? Brush.Parse("#353E4A") : Brushes.Black
            };
            if (axis) coordinates[key] = editor;
            string help = mass && shared
                ? $"Combined kilograms of {masses.Count} selected nodes. Editing this total divides it equally among them."
                : AttributeHelp(key);
            bool numeric = set != null && !Element.Reference(key) && key is not ("Name" or "Model" or "Source") &&
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            if (modelSelected && key == "Nodes") help = "All points in this model, including derived nodes.";
            string hint = help + (set == null ? "\nRead only." : numeric ? "\nEnter arithmetic such as 500 + 5, or drag the label horizontally. Hold Shift for fine adjustment." : "");
            ToolTip.SetTip(label, hint);
            ToolTip.SetTip(editor, help + "\n" + text);
            Grid.SetColumn(editor, 1);
            grid.Children.Add(label);
            grid.Children.Add(editor);
            Fields.Children.Add(grid);
            if (set == null) return;

            SelectionState? beforeSelection = null;
            void Commit(string before)
            {
                if (axis && current?.Type != "Cube") CommitPose(source);
                if (scene.Save() != before) PushUndo(before, beforeSelection!);
                Dispatcher.UIThread.Post(Refresh);
            }
            void Revert(string before, Exception error)
            {
                editor.Text = text;
                if (scene.Save() != before) Restore(SceneData.Read(before));
                Dispatcher.UIThread.Post(async () => await Dialog("Invalid attribute", error.Message));
            }

            bool confirmTotal = false;
            editor.GotFocus += (_, _) => { Stop(); text = editor.Text ?? text; };
            editor.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) editor.Text = text;
                confirmTotal = mass && shared && e.Key == Key.Enter;
                if (e.Key is Key.Enter or Key.Escape) cameras[0].Focus();
            };
            editor.LostFocus += (_, _) =>
            {
                if (editor.Text == text && !confirmTotal) return;
                confirmTotal = false;
                beforeSelection = CaptureSelection();
                var old = scene.Save();
                try
                {
                    var input = editor.Text?.Trim() ?? "";
                    if (numeric)
                    {
                        if (!Arithmetic.TryRead(input, out var result) ||
                            key is "Rank" or "NodesCount" or "SubNodesCount" && result != Math.Truncate(result))
                            throw new InvalidDataException("Enter a valid number or arithmetic expression.");
                        editor.Text = input = result.ToString("R", CultureInfo.InvariantCulture);
                    }
                    var start = axis && barriers.ContainsKey(owner) ? owner.Items.Where(n => n.Point).ToDictionary(n => n,n => n.Position) : null;
                    set(input);
                    owner.Apply();
                    if (axis) ClampEdit(owner,start,current);
                    text = editor.Text ?? "";
                    Commit(old);
                }
                catch (Exception ex) { Revert(old, ex); }
            };
            if (!numeric || current == null) return;
            bool whole = key is "NodesCount" or "Rank" or "SubNodesCount";
            double step = whole ? .2 : mass || key.StartsWith("Margin") || key.StartsWith("LCC") ? .01 : .1;
            bool positive = mass || key.StartsWith("Size") || key is "NodesCount" or "SubNodesCount" or "Radius1" or "Radius2" or "Length" or "MinLength" or "MaxLength";
            string? beforeDrag = null;
            Dictionary<Element, V>? initial = null;
            DragNumber(label,
                () => double.TryParse(editor.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN,
                value =>
                {
                    if (beforeDrag == null) return;
                    try
                    {
                        // Solve each update from the original pose to avoid incremental drift.
                        if (initial != null)
                            foreach (var (item, at) in initial)
                                if (item.Position != at) item.Position = at;
                        set(value.ToString("G10", CultureInfo.InvariantCulture));
                        owner.Apply();
                        if (axis) ClampEdit(owner,initial,current);
                        if (axis)
                            foreach (var (name, field) in coordinates) field.Text = current[name];
                        else editor.Text = mass ? masses.Display : current[key];
                        Draw();
                    }
                    catch (Exception ex)
                    {
                        var old = beforeDrag;
                        beforeDrag = null;
                        Revert(old, ex);
                    }
                },
                () =>
                {
                    initial = null;
                    if (beforeDrag != null) Commit(beforeDrag);
                    beforeDrag = null;
                }, step, positive ? 0 : double.MinValue, whole: whole, begin: () =>
                {
                    Stop();
                    beforeSelection = CaptureSelection();
                    beforeDrag = scene.Save();
                    if (axis) initial = owner.Items.Where(e => e.Point).ToDictionary(e => e, e => e.Position);
                });
        }

        void RenameModel(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Enter a model name.");
            owner.Name = name;
        }
        if (modelSelected)
        {
            Field("Model", owner.Name, RenameModel);
            Fields.Children.Add(Caption("Contents"));
            Field("Sources", owner.Parts.Count.ToString(), null);
            var counts = owner.Items.GroupBy(item => item.Section).ToDictionary(g => g.Key, g => g.Count());
            foreach (string section in new[] { "Nodes", "Edges", "Figures" })
                Field(section, counts.GetValueOrDefault(section).ToString(), null);
            Field("Elements", counts.Values.Sum().ToString(), null);
            var delete = Btn("", () => DeleteModel(owner));
            delete.Classes.Add("importAction");
            delete.Margin = new(6, 7);
            delete.HorizontalContentAlignment = HorizontalAlignment.Center;
            delete.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { MenuIcon("Delete")!, new TextBlock { Text = "Delete model", VerticalAlignment = VerticalAlignment.Center } }
            };
            delete.Foreground = Brush.Parse("#8B1818");
            ToolTip.SetTip(delete, "Remove this model and all its source groups from the scene.");
            Fields.Children.Add(delete);
            return;
        }
        if (current == null)
        {
            Field("Model", owner.Name, RenameModel);
            if (!source.IsPlaceholder) Field("Source", source.Name, s => source.Name = s);
            Field("Nodes", source.Nodes.Count().ToString(), null);
            if (source.Anchor != null) Fields.Children.Add(Btn("Detach from " + source.Anchor, () => { Record(); source.Anchor = null; source.Offsets.Clear(); Refresh(); }));
            var actions = new StackPanel { Margin = new(6, 7), Spacing = 4 };
            void ImportButton(string title, string command, string hint)
            {
                var button = Btn("", () => Run(command));
                button.Classes.Add("importAction");
                button.Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { MenuIcon(command)!, new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center } }
                };
                ToolTip.SetTip(button, hint);
                actions.Children.Add(button);
            }
            ImportButton("Import model…", "Model…", "Load a model from XML, OBJ or FBX");
            ImportButton("Add Into Model…", "Add Into Model…", $"Add a source to {owner.Name}");
            if (!source.IsPlaceholder) ImportButton("Import animation…", "Animation…", $"Load an animation for {owner.Name} / {source.Name}");
            Fields.Children.Add(actions);
            return;
        }

        var x = current;
        if (x.Type == "Cube")
        {
            foreach (var group in new[] { "Position (cm)", "Dimensions (cm)" })
            {
                Fields.Children.Add(Caption(group));
                foreach (char axis in "XYZ")
                {
                    bool size = group.StartsWith("Dimensions");
                    string key = (size ? "Size" : "") + axis;
                    Field(key, x[key], value =>
                    {
                        if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ||
                            !float.IsFinite(v) || size && v <= 0) throw new InvalidDataException("Dimensions must be positive.");
                        x.Set(key,v);
                        if (size) ClampEdit(owner,edited:x);
                    }, axis.ToString());
                }
            }
            var convert = Btn("Convert to XML mesh", () =>
            {
                Record();
                selected = Blocks.Convert(owner,source,x).ToHashSet();
                show.Add("Triangle"); Refresh();
            });
            convert.Classes.Add("importAction");
            convert.Margin = new(6);
            Fields.Children.Add(convert);
            return;
        }
        Field("Name", x.Name, s => owner.Rename(x, s));
        if (x.Type is "Node" or "MacroNode")
        {
            var types = new ComboBox { ItemsSource = new[] { "Node", "MacroNode" }, SelectedItem = x.Type,
                HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = source.Anchor == null && !owner.Parts.Any(p => p.Anchor == x.Name) };
            var row = new Grid { ColumnDefinitions = new("108,*") };
            row.Children.Add(new TextBlock { Text = "Type", Margin = new(5, 0), VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(types, 1);
            row.Children.Add(types);
            Fields.Children.Add(row);
            types.SelectionChanged += (_, _) =>
            {
                if (types.SelectedItem is not string type || x.Type == type) return;
                Stop(); Record();
                x["Type"] = type;
                x.SetChildren([]);
                Refresh();
            };
            if (x.Type == "MacroNode") Fields.Children.Add(Btn("Set up child nodes…", async () =>
            {
                Stop();
                ChildSelection.Clear();
                var (accepted, _) = await PickPivot(0, x);
                if (accepted && ChildSelection.Count > 0)
                {
                    Record();
                    x.SetChildren(ChildSelection.ToArray());
                    Refresh();
                }
                ChildSelection.Clear();
            }));
        }
        string[] flags = ["Fixed", "Visible", "Collisible", "Cloth"];
        bool derived = source.Anchor != null;
        bool locked = derived || x.F("Fixed") != 0 || owner.Items.Any(edge => edge.Type == "Edge" && edge.F("Fixed") != 0 && (edge["End1"] == x.Name || edge["End2"] == x.Name));
        string Group(string k) => k switch
        {
            "X" or "Y" or "Z" => "Position  (cm)" + (locked ? derived ? "   ·   Derived" : "   ·   Locked" : ""),
            "Mass" or "Rank" or "Attenuation" => "Physics",
            "End1" or "End2" or "Node1" or "Node2" or "Node3" or "Edge" => "Connections",
            _ => "Properties"
        };
        var keys = x.A.Keys.Where(k => k is not ("Type" or "Mass") && !Element.ObsoleteAttribute(k) && !(flags.Contains(k) && x[k] is "0" or "1")).ToList();
        if (masses.Count != 0) keys.Add("Mass");
        foreach (var section in keys.GroupBy(Group).OrderBy(group => group.Key.StartsWith("Position") ? 0 : group.Key == "Physics" ? 1 : 2))
        {
            Fields.Children.Add(Caption(section.Key));
            foreach (var k in section.OrderBy(k => k == "Mass" ? 0 : 1))
            {
                if (k == "Mass")
                {
                    Field("Mass", masses.Display, masses.Distribute, shared ? "Total mass (kg)" : "Mass (kg)");
                    if (shared) Fields.Children.Add(new TextBlock
                    {
                        Text = $"Edits split the total equally across {masses.Count} nodes.",
                        Padding = new(5, 2), TextWrapping = TextWrapping.Wrap,
                        Background = Brush.Parse("#EAF2FF"), Foreground = Brush.Parse("#193E71")
                    });
                    continue;
                }
                var value = x[k];
                bool axis = k is "X" or "Y" or "Z";
                string title = k is "Length" or "MinLength" or "MaxLength" or "Radius1" or "Radius2" ? k + " (cm)" : k;
                Field(k, value, axis && locked || x.Type == "MacroNode" && (k == "NodesCount" || k.StartsWith("ChildNode")) ? null : s =>
                {
                    if (Element.Reference(k))
                    {
                        if (!owner.Index().ContainsKey(s)) throw new InvalidDataException("Unknown reference.");
                    }
                    else if (float.TryParse(value, CultureInfo.InvariantCulture, out _))
                    {
                        if (!float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || !float.IsFinite(f) ||
                            f < 0 && k is "Length" or "Radius1" or "Radius2" or "NodesCount") throw new InvalidDataException("Invalid " + k);
                        if (axis)
                        {
                            var p = x.Position;
                            p["XYZ".IndexOf(k)] = f;
                            owner.Transform([x], _ => p, true);
                            return;
                        }
                    }
                    x[k] = s;
                    if (k.StartsWith("LCC")) x.MacroOffset = default;
                    if (k.StartsWith("LCC") && x.F("NodesCount") >= 2)
                    {
                        var last = k == "LCC1" ? "LCC2" : "LCC1";
                        x.Set(last, 1 - x.A.Keys.Where(a => a.StartsWith("LCC") && a != last).Sum(a => x.F(a)));
                    }
                }, title);
            }
        }

        Grid options = new() { ColumnDefinitions = new("*,*") };
        int i = 0;
        foreach (string key in flags.Where(k => x[k] is "0" or "1"))
        {
            bool state = x[key] == "1";
            var toggle = Btn("", () => { Record(); x[key] = state ? "0" : "1"; Refresh(); });
            toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
            toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
            toggle.Height = 21;
            toggle.Padding = new(5, 0);
            var marker = new Border
            {
                Width = 12, Height = 12, BorderBrush = Brush.Parse("#59616A"), BorderThickness = new(1),
                Background = state ? Brush.Parse("#1C4C84") : Brushes.White,
                Child = state ? new TextBlock { Text = "✓", Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null
            };
            toggle.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 5,
                Children = { marker, new TextBlock { Text = key, Foreground = Brushes.Black, VerticalAlignment = VerticalAlignment.Center } }
            };
            ToolTip.SetTip(toggle, AttributeHelp(key) + "\n" + (state ? "On" : "Off"));
            if (i % 2 == 0) options.RowDefinitions.Add(new RowDefinition(21, GridUnitType.Pixel));
            Grid.SetColumn(toggle, i % 2);
            Grid.SetRow(toggle, i / 2);
            options.Children.Add(toggle);
            i++;
        }
        Fields.Children.Add(options);
        if (selected.Count == 1 && x.Type == "Node")
            foreach (var group in owner.Parts.Where(p => !p.Items.Contains(x) && p.Nodes.Any() && p.Nodes.All(n => n.Type == "Node") && p.Keys.Count == 0))
            {
                Fields.Children.Add(Btn("Attach " + group.Name + " to this node", () =>
                {
                    try { Record(); owner.Attach(group, x); Refresh(); }
                    catch (Exception ex) { _ = Dialog("Attachment", ex.Message); }
                }));
            }
    }
    static void RemoveElements(Model model, IEnumerable<Element> elements)
    {
        var gone = elements.Select(x => x.Name).ToHashSet(); int count;
        do { count = gone.Count; foreach (var x in model.Items) if (x.A.Any(a => Element.Reference(a.Key) && gone.Contains(a.Value))) gone.Add(x.Name); } while (count != gone.Count);
        foreach (var p in model.Parts)
        {
            if (p.Anchor != null && gone.Contains(p.Anchor)) { p.Anchor = null; p.Offsets.Clear(); }
            foreach (var name in gone) p.Offsets.Remove(name);
            p.Items.RemoveAll(x => gone.Contains(x.Name)); foreach (var key in p.Keys.Values) foreach (var name in gone) key.Points.Remove(name);
        }
    }
    void Edit(string n)
    {
        if (n == "Select All") { SelectGroup(model, model.Items.Where(Allows)); return; }
        void BeginEdit()
        {
            Record();
            selectedSections.Clear(); selectedSources.Clear(); modelSelected = false; joint = null;
        }
        if (n is "Create MacroNode" or "Create CenterOfMass")
        {
            var nodes = selected.Where(x => x.Type == "Node").ToArray();
            if (nodes.Length == 0) throw new InvalidDataException("Select one or more regular nodes first.");
            if (n == "Create MacroNode" && nodes.Length > 4) throw new InvalidDataException("Select up to four nodes.");
            BeginEdit(); var type = n == "Create MacroNode" ? "MacroNode" : "CenterOfMass";
            var taken = model.Index().Keys.ToHashSet();
            var name = type == "CenterOfMass" && !taken.Contains("COM") ? "COM" : Model.Unique(taken, type + "-");
            var mass = nodes.Sum(x => x.F("Mass", 1));
            var pos = nodes.Aggregate(V.Zero, (v, x) => v + x.Position * (mass > 0 && type == "CenterOfMass" ? x.F("Mass", 1) / mass : 1f / nodes.Length));
            var point = Element.Create(name, "Node", pos); point["Type"] = type; point.Set("NodesCount", nodes.Length);
            if (type == "MacroNode") point.SetChildren(nodes);
            else
            {
                point.Set("Mass", mass);
                show.Add("Center of Mass");
                for (int i = 1; i <= nodes.Length; i++) point["ChildNode" + i] = nodes[i - 1].Name;
            }
            part.Items.Add(point); selected = [point]; model.Apply(); Refresh(); return;
        }
        if (n is "Copy" or "Cut" or "Duplicate")
        {
            var group = selected.Union(model.Vertices(selected)).ToHashSet();
            foreach (var e in selected.Where(e => e.Type == "Capsule")) if (model.Index().TryGetValue(e["Edge"], out var link)) group.Add(link);
            clipboard = model.Items.Where(group.Contains).Select(x => new Element { Name = x.Name, A = new(x.A), MacroOffset = x.MacroOffset }).ToList();
            if (n == "Copy") return;
        }
        BeginEdit(); chain.Clear();
        if (n is "Cut" or "Delete")
        {
            RemoveElements(model, selected);
            selected.Clear();
        }
        else
        {
            var taken = model.Items.Select(e => e.Name).ToHashSet();
            var map = clipboard.ToDictionary(x => x.Name, x => Model.Unique(taken, x.Name + "-"));
            selected.Clear();
            foreach (var x in clipboard)
            {
                Element copy = new() { Name = map[x.Name], A = new(x.A), MacroOffset = x.MacroOffset }; copy.Remap(map);
                if (copy.Point) copy.Position += V.UnitX * 10;
                selected.Add(copy); part.Items.Add(copy);
            }
        }
        model.Apply(); Refresh();
    }
}
