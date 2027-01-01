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
        Hints.Set(label,text);
        return label;
    }

    static string AttributeHelp(string key) => key switch
    {
        "Model" => "Give this model a name you can recognize in the hierarchy.",
        "Sources" => "How many files and groups belong to this model.",
        "Edges" => "How many edges and muscles connect points in this model.",
        "Figures" => "How many shapes, such as triangles and capsules, belong to this model.",
        "Elements" => "The total number of objects in this model.",
        "Source" => "Change the name shown in the hierarchy and timeline.",
        "Nodes" => "Counts points in this group, including points that follow other nodes.",
        "Name" => "Choose a unique name within this model. Links and keyframes update automatically.",
        "X" => "Position along the horizontal X axis in centimeters.",
        "Y" => "Height in centimeters. Increase it to move up.",
        "Z" => "Position along the depth axis in centimeters.",
        "SizeX" => "Width in centimeters. Enter a number greater than zero.",
        "SizeY" => "Height in centimeters. Enter a number greater than zero.",
        "SizeZ" => "Depth in centimeters. Enter a number greater than zero.",
        "Mass" => "Set the mass of each node in kilograms. Use zero or a positive number.",
        "Rank" => "Double-click a node to select its branch. The selection follows connections from lower to higher ranks.",
        "Fixed" => "Pin a node during physics and indirect edits. Select it directly to reposition it. Fixed edges lock both endpoints. Press F to toggle.",
        "Visible" => "Show or hide this object in the scene. Press H to switch visibility.",
        "Collisible" => "Let this object collide with other objects. Press C to switch collisions on or off.",
        "Cloth" => "Let physics move this node when animation does not control it. Cloth nodes appear red. Turning Cloth off removes Attenuation.",
        "Attenuation" => "Control how much motion carries over each step. 0 keeps it, 1 stops it. Negative values increase speed. Values above 1 reverse direction and above 2 also increase speed.",
        "BodyPart" or "Bodypart" => "Choose which body part this edge represents in Shadow Fight 2.",
        "Defense" => "Choose the defense used for this body part in Shadow Fight 2.",
        "Length" => "Distance in centimeters that this link tries to keep between its two nodes during physics.",
        "NodesCount" => "How many other nodes this point uses to find its position.",
        "End1" or "End2" => "Enter the node name for this end of the link.",
        "Node1" or "Node2" or "Node3" => "Enter the node name for this corner of the triangle.",
        "Edge" => "Enter the name of the edge or muscle the capsule follows.",
        "Radius1" or "Radius2" => "Distance from the center to the surface at this end of the capsule, in centimeters.",
        "Margin1" or "Margin2" => "0 starts at this end. 1 reaches the other end. Negative values extend outward. Hold Shift while dragging the white dot to stay within 0–1.",
        _ when key.StartsWith("LCC") => "Set how much the matching child node affects this point. Another weight adjusts so the total stays at 1. Negative values are allowed.",
        _ when key.StartsWith("ChildNode") => "The name of a node that helps position this point.",
        _ => "This value is saved in the XML. Its effect in the game is unknown."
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

    static string? CommonValue(IEnumerable<Element> items, string key)
    {
        string? first = null;
        foreach (var item in items)
        {
            first ??= item[key];
            if (first != item[key] &&
                !(double.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) &&
                  double.TryParse(item[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var b) && a == b))
                return null;
        }
        return first;
    }

    internal void Inspect()
    {
        coordinates.Clear();
        Fields.Children.Clear();
        // A focus change can update selected before a text edit commits.
        var targets = selected.ToHashSet();
        if (targets.Count == 0 && !modelSelected && part.Primitive is { } primitive && selectedSources.Contains(part))
            targets.Add(primitive);
        var current = targets.LastOrDefault();
        var masses = new NodeMass(targets);
        bool batch = targets.Count > 1;
        bool shared = batch && masses.Count > 0;
        var source = part;
        var owner = model;
        if (modelSelected) Fields.Children.Add(Caption(owner.Name + "   ·   Model", true));
        else if (batch) Fields.Children.Add(Caption($"{targets.Count} selected   ·   Shared Properties", true));
        else if (current != null) Fields.Children.Add(Caption(current.Name + "   ·   " + current.Type, true));

        void Field(string key, string text, Action<string>? set, string? title = null, bool mixed = false, bool total = false)
        {
            bool mass = key == "Mass";
            bool axis = key is "X" or "Y" or "Z";
            bool translate = batch && axis;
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
                Text = mixed ? "" : text, PlaceholderText = mixed || batch && axis ? "Mixed" : null,
                IsReadOnly = set == null, BorderBrush = Brush.Parse("#B5BAC2"),
                Background = set == null ? Brush.Parse("#E9EBEE") : Brushes.White,
                Foreground = set == null ? Brush.Parse("#353E4A") : Brushes.Black
            };
            if (axis) coordinates[key] = editor;
            string help = mass && set == null ? "Sum of the physical node masses in this model." : total
                ? $"Total mass of {masses.Count} selected nodes in kilograms. Changing it divides the mass equally."
                : AttributeHelp(key);
            bool numeric = set != null && !Element.Reference(key) && key is not ("Name" or "Model" or "Source") &&
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            if (modelSelected && key == "Nodes") help = "Counts all points in this model, including points that follow other nodes.";
            string heading = title ?? key;
            if (key is "SizeX" or "SizeY" or "SizeZ") heading = $"Size along {title}";
            if (key.StartsWith("LCC")) heading = $"Child Weight ({key})";
            if (set == null) heading += " (Read Only)";
            string hint = translate ? "Drag the label to move the group together. Enter a value to line up all selected points."
                : "Drag the label left or right. Hold Shift for smaller changes.";
            Hints.Set(label,heading,numeric ? help + "\n" + hint : help);
            string edit = set == null ? "" : mixed ? "One entry changes all selected objects."
                : numeric ? "Enter a number or a calculation such as 10 + 5." : "Press Enter to apply or Esc to cancel.";
            Hints.Set(editor,heading,edit.Length == 0 ? help : help + "\n" + edit);
            Grid.SetColumn(editor, 1);
            grid.Children.Add(label);
            grid.Children.Add(editor);
            Fields.Children.Add(grid);
            if (set == null) return;

            SelectionState? beforeSelection = null;
            void Commit(string before, Dictionary<Element,V>? start)
            {
                if (start != null && ModellingMode)
                {
                    bool valid = CommitGeometry(owner,start,before,beforeSelection!);
                    Dispatcher.UIThread.Post(() => { Refresh(); if (!valid) ShowInvalidLink(); });
                    return;
                }
                if (start != null)
                    foreach (var layer in owner.Parts.Where(p => p.Tracks.Any(n =>
                        start.TryGetValue(n,out var original) && n.Position != original))) CommitPose(layer);
                if (scene.Save() != before) PushUndo(before, beforeSelection!);
                Dispatcher.UIThread.Post(Refresh);
            }
            void Revert(string before, Exception error)
            {
                editor.Text = text;
                if (scene.Save() != before) Restore(SceneData.Read(before));
                Dispatcher.UIThread.Post(async () => await Dialog("Invalid Attribute", error.Message));
            }

            bool confirmTotal = false;
            editor.GotFocus += (_, _) => { Stop(); text = editor.Text ?? ""; };
            editor.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape) editor.Text = text;
                confirmTotal = total && e.Key == Key.Enter;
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
                            key is "Rank" or "NodesCount" && result != Math.Truncate(result))
                            throw new InvalidDataException("Enter a valid number or arithmetic expression.");
                        editor.Text = input = result.ToString("R", CultureInfo.InvariantCulture);
                    }
                    var start = axis ? owner.Items.Where(n => n.Point).ToDictionary(n => n,n => n.Position) : null;
                    set(input);
                    owner.Apply();
                    if (axis) ConstrainEdit(owner,start!);
                    text = editor.Text ?? "";
                    Commit(old,start);
                }
                catch (Exception ex) { Revert(old, ex); }
            };
            if (!numeric || current == null) return;
            bool whole = key is "NodesCount" or "Rank";
            double step = whole ? .2 : mass || key.StartsWith("Margin") || key.StartsWith("LCC") ? .01 : .1;
            bool positive = mass || key.StartsWith("Size") || key is "NodesCount" or "Radius1" or "Radius2" or "Length";
            string? beforeDrag = null;
            Dictionary<Element, V>? initial = null;
            DragNumber(label,
                () => translate ? 0 : double.TryParse(mixed ? current[key] : editor.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN,
                value =>
                {
                    if (beforeDrag == null) return;
                    try
                    {
                        // Solve each update from the original pose to avoid incremental drift.
                        if (initial != null)
                            foreach (var (item, at) in initial)
                                if (item.Position != at) item.Position = at;
                        if (translate)
                            TranslateBatch(owner,targets,initial!,"XYZ".IndexOf(key),(float)value);
                        else
                        {
                            set(value.ToString("G10", CultureInfo.InvariantCulture));
                            owner.Apply();
                            if (axis) ConstrainEdit(owner,initial!);
                        }
                        if (axis)
                            foreach (var (name, field) in coordinates) field.Text = CommonValue(targets,name) ?? "";
                        else editor.Text = total ? masses.Display : current[key];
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
                    if (beforeDrag != null) Commit(beforeDrag,initial);
                    initial = null;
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
                Children = { MenuIcon("Delete")!, new TextBlock { Text = "Delete Model", VerticalAlignment = VerticalAlignment.Center } }
            };
            delete.Foreground = Brush.Parse("#8B1818");
            Hints.Set(delete,"Delete Model","Remove this model and everything inside it from the scene.");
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
                Hints.Set(button,title.TrimEnd('…'),hint);
                actions.Children.Add(button);
            }
            ImportButton("Import Model…", "Model…", "Open an XML, OBJ or FBX file as a model.");
            ImportButton("Add into Model…", "Add into Model…", $"Add a file to {owner.Name} without creating another model.");
            if (!source.IsPlaceholder) ImportButton("Import Animation…", "Animation…", $"Load motion from a Bin or Bytes file for {source.Name} in {owner.Name}.");
            Fields.Children.Add(actions);
            return;
        }

        var x = current;
        if (targets.All(t => t.IsBlock))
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
                        foreach (var cube in targets)
                        {
                            if (!size || cube.Type != "Trapezoid") { cube.Set(key,v); continue; }
                            var original = Blocks.Size(cube);
                            float rise = Blocks.Rise(cube);
                            if (axis == 'Y') cube.Set(key, Math.Max(rise + .005f, v));
                            else
                            {
                                V factor = V.One;
                                int i = "XYZ".IndexOf(axis);
                                factor[i] = v / original[i];
                                Blocks.Scale(cube, original, rise, factor, false);
                            }
                        }
                        if (size) foreach (var cube in targets) ClampEdit(owner,edited:cube);
                    }, axis.ToString(), CommonValue(targets,key) == null);
                }
            }
            Fields.Children.Add(Caption("Physics"));
            Options(["Fixed","Collisible"]);
            if (batch) return;
            var convert = Btn("Convert to XML Mesh", () =>
            {
                Record();
                selected = [.. Blocks.Convert(owner,source,x)];
                show.Add("Triangle"); Refresh();
            });
            Hints.Set(convert,"Convert to XML Mesh","Replace this solid shape with editable nodes, edges and triangles. It will stop behaving as a single block.");
            convert.Classes.Add("importAction");
            convert.Margin = new(6);
            Fields.Children.Add(convert);
            return;
        }
        if (!batch) Field("Name", x.Name, s => owner.Rename(x, s));
        if (targets.All(t => t.Type is "Node" or "MacroNode"))
        {
            var types = new ComboBox { ItemsSource = new[] { "Node", "MacroNode" }, SelectedItem = CommonValue(targets, "Type"), PlaceholderText = "Mixed",
                HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = owner.CanChangeType(targets) };
            var row = new Grid { ColumnDefinitions = new("108,*") };
            row.Children.Add(new TextBlock { Text = "Type", Margin = new(5, 0), VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(types, 1);
            row.Children.Add(types);
            Fields.Children.Add(row);
            types.SelectionChanged += (_, _) =>
            {
                if (types.SelectedItem is not string type || targets.All(t => t.Type == type)) return;
                Record();
                foreach (var target in targets) target.ChangeNodeType(type);
                Refresh();
            };
        }
        if (targets.All(t => t.Type == "MacroNode") || targets.All(t => t.Type == "CenterOfMass"))
        {
            var setup = Btn("Set Up Child Nodes…", async () =>
            {
                Stop();
                ChildEdit edit;
                try { edit = new ChildEdit(owner, targets); }
                catch (InvalidDataException error) { await Dialog("Child Nodes", error.Message); return; }
                var (accepted, _) = await PickPivot(0, edit);
                if (!accepted) return;
                edit.Apply(Record);
                Refresh();
            });
            setup.Classes.Add("importAction");
            setup.HorizontalContentAlignment = HorizontalAlignment.Center;
            var clear = Btn("Clear Children", () =>
            {
                Record();
                foreach (var target in targets) target.SetChildren([]);
                Refresh();
            });
            clear.IsEnabled = targets.Any(t => t.F("NodesCount") > 0);
            clear.Classes.Add("importAction");
            clear.HorizontalContentAlignment = HorizontalAlignment.Center;
            var actions = new Grid { ColumnDefinitions = new("3*,2*"), ColumnSpacing = 5, Margin = new(5) };
            Grid.SetColumn(clear, 1);
            actions.Children.Add(setup);
            actions.Children.Add(clear);
            Fields.Children.Add(actions);
        }
        string[] flags = ["Fixed", "Visible", "Collisible", "Cloth"];
        bool derived = owner.Parts.Any(p => p.Anchor != null && p.Nodes.Any(targets.Contains));
        var names = targets.Select(t => t.Name).ToHashSet();
        bool locked = derived || owner.Items.Any(edge =>
            edge.Type == "Edge" && edge.F("Fixed") != 0 && (names.Contains(edge["End1"]) || names.Contains(edge["End2"])));
        string Group(string k) => k switch
        {
            "X" or "Y" or "Z" => "Position  (cm)" + (locked ? derived ? "   ·   Derived" : "   ·   Locked" : ""),
            "Mass" or "Rank" or "Attenuation" => "Physics",
            "End1" or "End2" or "Node1" or "Node2" or "Node3" or "Edge" => "Connections",
            _ => "Properties"
        };
        var toggles = flags.Where(k => targets.All(t => t[k] is "0" or "1")).ToArray();
        bool ShowAttribute(string key)
        {
            if (key is "Type" or "Mass" || x.ObsoleteAttribute(key) || toggles.Contains(key)) return false;
            if (!batch) return true;
            // Connections and child weights depend on each object's topology.
            if (Element.Reference(key) || key is "NodesCount" || key.StartsWith("LCC")) return false;
            return !flags.Contains(key) && targets.All(t => t.A.ContainsKey(key));
        }
        var keys = x.A.Keys.Where(ShowAttribute).ToList();
        if (targets.FirstOrDefault(n => n.Type == "CenterOfMass") is { } center)
            Field("Mass",center["Mass"],null,"Total Mass (kg)");
        else if (masses.Count == targets.Count) keys.Add("Mass");
        if (batch && keys.Count == 0 && toggles.Length == 0)
            Fields.Children.Add(new TextBlock { Text = "No shared editable properties.", Margin = new(5) });
        foreach (var section in keys.GroupBy(Group).OrderBy(group => group.Key.StartsWith("Position") ? 0 : group.Key == "Physics" ? 1 : 2))
        {
            Fields.Children.Add(Caption(section.Key));
            foreach (var k in section.OrderBy(k => k == "Mass" ? 0 : 1))
            {
                if (k == "Mass")
                {
                    if (shared)
                        Field("Mass", x["Mass"], value =>
                        {
                            if (!float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ||
                                !float.IsFinite(f) || f < 0) throw new InvalidDataException("Enter a non-negative mass.");
                            foreach (var item in targets) item.Set("Mass",f);
                        }, "Mass Each (kg)", CommonValue(targets,"Mass") == null);
                    Field("Mass", masses.Display, masses.Distribute, shared ? "Total Mass (kg)" : "Mass (kg)", total: shared);
                    if (shared) Fields.Children.Add(new TextBlock
                    {
                        Text = $"Total mass is divided equally among {masses.Count} nodes when edited.",
                        Padding = new(5, 2), TextWrapping = TextWrapping.Wrap,
                        Background = Brush.Parse("#EAF2FF"), Foreground = Brush.Parse("#193E71")
                    });
                    continue;
                }
                var value = x[k];
                bool axis = k is "X" or "Y" or "Z";
                string title = k is "Length" or "Radius1" or "Radius2" ? k + " (cm)" : k;
                Field(k, value, axis && locked || x.Type is ("MacroNode" or "CenterOfMass") && (k == "NodesCount" || k.StartsWith("ChildNode")) ? null : s =>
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
                            int coordinate = "XYZ".IndexOf(k);
                            if (targets.Any(n => n.Type == "CenterOfMass"))
                            {
                                V shift = default;
                                shift[coordinate] = f - targets.First(n => n.Type == "CenterOfMass").Position[coordinate];
                                owner.Transform(targets,p => p + shift,ModellingMode);
                            }
                            else owner.Transform(targets, p => { p[coordinate] = f; return p; }, ModellingMode);
                            return;
                        }
                    }
                    foreach (var item in targets) item[k] = s;
                    if (k.StartsWith("LCC")) x.MacroOffset = default;
                    if (k.StartsWith("LCC") && x.F("NodesCount") >= 2)
                    {
                        var last = k == "LCC1" ? "LCC2" : "LCC1";
                        x.Set(last, 1 - x.A.Keys.Where(a => a.StartsWith("LCC") && a != last).Sum(a => x.F(a)));
                    }
                }, title, CommonValue(targets,k) == null);
            }
        }

        Options(toggles);

        void Options(string[] properties)
        {
            Grid options = new() { ColumnDefinitions = new("*,*") };
            int i = 0;
            foreach (string key in properties)
            {
                var state = CommonValue(targets,key);
                var toggle = Btn("", () =>
                {
                    Record();
                    foreach (var item in targets)
                    {
                        if (key == "Cloth") item.SetCloth(state != "1");
                        else item[key] = state == "1" ? "0" : "1";
                    }
                    Refresh();
                });
                toggle.HorizontalAlignment = HorizontalAlignment.Stretch;
                toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
                toggle.Height = 21;
                toggle.Padding = new(5, 0);
                var marker = new Border
                {
                    Width = 12, Height = 12, BorderBrush = Brush.Parse("#59616A"), BorderThickness = new(1),
                    Background = state != "0" ? Brush.Parse("#1C4C84") : Brushes.White,
                    Child = state != "0" ? new TextBlock { Text = state == null ? "−" : "✓", Foreground = Brushes.White, FontSize = 10, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } : null
                };
                toggle.Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 5,
                    Children = { marker, new TextBlock { Text = key, Foreground = Brushes.Black, VerticalAlignment = VerticalAlignment.Center } }
                };
                string description = !x.IsBlock ? AttributeHelp(key) : key == "Fixed"
                    ? "Keep this primitive in place during physics. Press F to toggle Fixed."
                    : "Block other objects and collide with the ground. Press C to toggle Collisible.";
                if (key == "Fixed" && targets.Any(t => !t.Point && t.Type != "Edge"))
                    description = "Change the Fixed setting saved in the XML. Only fixed edges lock both endpoints.";
                var status = state switch { "1" => "on", "0" => "off", _ => "mixed" };
                Hints.Set(toggle,$"{key} ({status})",description +
                    (state == null ? "\nClick to turn this on for all selected objects." : ""));
                if (i % 2 == 0) options.RowDefinitions.Add(new RowDefinition(21, GridUnitType.Pixel));
                Grid.SetColumn(toggle, i % 2);
                Grid.SetRow(toggle, i / 2);
                options.Children.Add(toggle);
                i++;
            }
            if (properties.Length > 0)
            {
                if (batch) Fields.Children.Insert(1,options);
                else Fields.Children.Add(options);
            }
        }
        if (selected.Count == 1 && x.Type == "Node")
            foreach (var group in owner.Parts.Where(p => !p.Items.Contains(x) && p.Nodes.Any() && p.Nodes.All(n => n.Type == "Node") && p.LastFrame < 0))
            {
                Fields.Children.Add(Btn("Attach " + group.Name + " to this node", () =>
                {
                    try { Record(); owner.Attach(group, x); Refresh(); }
                    catch (Exception ex) { _ = Dialog("Attachment", ex.Message); }
                }));
            }
    }
    void TranslateBatch(Model owner, HashSet<Element> targets, Dictionary<Element,V> initial, int axis, float delta)
    {
        if (targets.All(t => !t.IsBlock))
        {
            V translation = default;
            translation[axis] = delta;
            owner.Transform(targets,p => p + translation,ModellingMode);
            ConstrainEdit(owner,initial);
            return;
        }
        if (scene.Ground && axis == 1 && delta < 0)
        {
            var contacts = Contacts(owner);
            foreach (var item in targets)
                if (contacts.Contains(item.Name))
                    delta = Math.Max(delta, Math.Min(0,Floor.Height(item)-initial[item].Y));
        }
        V offset = default;
        offset[axis] = delta;
        if (delta != 0 && barriers.TryGetValue(owner,out var world))
        {
            var group = targets.Select(t => t.Name).ToHashSet();
            var start = initial.ToDictionary(p => p.Key.Name,p => p.Value);
            var pose = new Dictionary<string,V>(start);
            foreach (var name in group) pose[name] += offset;
            world.Resolve(pose,start,group.Contains,translationAxis: axis);
            var first = targets.First();
            float end = pose[first.Name][axis];
            float origin = initial[first][axis];
            if (end != origin + delta)
                offset[axis] = Math.Clamp(end-origin,Math.Min(0,delta),Math.Max(0,delta));
        }
        owner.Transform(targets, p => p + offset, true);
    }

    static void RemoveElements(Model model, IEnumerable<Element> elements)
    {
        var gone = elements.Select(x => x.Name).ToHashSet(); int count;
        do { count = gone.Count; foreach (var x in model.Items) if (x.A.Any(a => Element.Reference(a.Key) && gone.Contains(a.Value))) gone.Add(x.Name); } while (count != gone.Count);
        foreach (var p in model.Parts)
        {
            if (p.Anchor != null && gone.Contains(p.Anchor)) { p.Anchor = null; p.Offsets.Clear(); }
            foreach (var name in gone) p.Offsets.Remove(name);
            foreach (var contacts in p.Fulcrums.Values) foreach (var name in gone) contacts.Remove(name);
            p.Items.RemoveAll(x => gone.Contains(x.Name)); foreach (var key in p.AllPoses) foreach (var name in gone) key.Points.Remove(name);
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
        if (n is "Copy" or "Cut" or "Duplicate")
        {
            var group = selected.Union(model.Vertices(selected)).ToHashSet();
            foreach (var e in selected.Where(e => e.Type == "Capsule")) if (model.Index().TryGetValue(e["Edge"], out var link)) group.Add(link);
            clipboard = model.Items.Where(group.Contains).Select(x => new Element { Name = x.Name, A = new(x.A), MacroOffset = x.MacroOffset, Orientation = x.Orientation }).ToList();
            if (n == "Copy") return;
        }
        BeginEdit(); chain.Clear();
        if (n is "Cut" or "Delete")
        {
            var primitives = model.Parts.Where(p => p.Primitive is { } b && selected.Contains(b)).ToArray();
            RemoveElements(model, selected);
            foreach (var p in primitives) model.Parts.Remove(p);
            if (model.Parts.Count == 0) model.Parts.Add(new());
            if (!model.Parts.Contains(part)) part = model.Parts[0];
            selected.Clear();
        }
        else
        {
            var taken = model.Items.Select(e => e.Name).ToHashSet();
            var map = clipboard.ToDictionary(x => x.Name, x => Model.Unique(taken, x.Name + "-"));
            selected.Clear();
            foreach (var x in clipboard)
            {
                Element copy = new() { Name = map[x.Name], A = new(x.A), MacroOffset = x.MacroOffset, Orientation = x.Orientation }; copy.Remap(map);
                if (copy.Point) copy.Position += V.UnitX * 10;
                selected.Add(copy);
                if (copy.IsBlock) part = AddPrimitive(copy);
                else { part = XmlTarget(); part.Items.Add(copy); }
            }
        }
        model.Apply(); Refresh();
    }
}
