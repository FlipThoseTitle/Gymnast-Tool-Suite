namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal bool ModellingMode { get; private set; }
    readonly List<Control> modelControls = [], motionControls = [];
    readonly HashSet<string> suspendedOverlays = [];
    PhysicsMode previousPhysics;
    string previousFilter = filters[0];
    int previousOnion;
    GridLength timelineHeight, splitterHeight, viewHeight;

    static bool MotionOnly(string name) => name is "Auto Physics" or "Trajectory Path" or
        "Trajectory Edit" or "Angular Momentum" or "Onion Skin" or "Onion Keys" || skins.Contains(name);

    void ToggleModelling()
    {
        if (cameras.Any(c => c.BusyEditing) || pivotChoice != null) return;
        Stop();
        FinishScrub();
        if (AutoOpen) CloseAuto();
        if (PreviewingTween) CancelTween();
        IntervalEditing = Stretching = timeline.EditingKeys = false;
        tool = "Select";
        chain.Clear();
        ModellingMode = !ModellingMode;
        var rows = WorkspaceGrid.RowDefinitions;
        if (ModellingMode)
        {
            previousFilter = filter;
            filter = filters[0];
            previousPhysics = Mode;
            previousOnion = onion;
            onion = 0;
            suspendedOverlays.Clear();
            suspendedOverlays.UnionWith(show.Where(MotionOnly));
            show.ExceptWith(suspendedOverlays);
            timelineHeight = rows[4].Height;
            viewHeight = rows[2].Height;
            rows[2].Height = new GridLength(1,GridUnitType.Star);
            splitterHeight = rows[3].Height;
            rows[3].Height = rows[4].Height = new GridLength(0);
            AttributeTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        }
        else
        {
            filter = previousFilter;
            onion = previousOnion;
            show.UnionWith(suspendedOverlays);
            rows[2].Height = viewHeight;
            rows[3].Height = splitterHeight;
            rows[4].Height = timelineHeight;
        }
        foreach (var control in modelControls) control.IsVisible = ModellingMode;
        foreach (var control in motionControls) control.IsVisible = !ModellingMode;
        foreach (var (name,item) in checks)
            if (MotionOnly(name)) item.IsVisible = !ModellingMode;
        TimelinePanel.IsVisible = TimelineSplitter.IsVisible = !ModellingMode;
        PhysicsTab.IsVisible = TweenTab.IsVisible = !ModellingMode;
        foreach (var (name,button) in buttons) Hints.Tool(button,name,ModellingMode);
        SetMode(ModellingMode ? PhysicsMode.Off : previousPhysics);
        cameras[0].Focus();
    }

    // Moving a macro can change its child weights and offset. Restore the
    // complete point data in place so selection and inspector bindings survive.
    internal bool CommitGeometry(Model owner, Dictionary<Element,V> initial, string before, SelectionState selection)
    {
        if (Modelling.ResizeLinks(owner,initial))
        {
            if (scene.Save() != before) PushUndo(before,selection);
            return true;
        }
        var original = SceneData.FromSnapshot(before).Models[scene.Models.IndexOf(owner)].Index();
        foreach (var node in initial.Keys.Concat(selected.Where(e => e.Type == "Capsule")))
        {
            var saved = original[node.Name];
            node.A = saved.A;
            node.MacroOffset = saved.MacroOffset;
            node.Orientation = saved.Orientation;
        }
        return false;
    }

    internal void ShowInvalidLink() =>
        ModelHint.Text = "Edit cancelled. Keep links separated and triangles non-collinear.";

    bool ModelShortcut(KeyEventArgs e)
    {
        if (ModellingMode && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Control &&
            e.Key is Key.NumPad1 or Key.NumPad3 or Key.NumPad5 or Key.NumPad7 or Key.Decimal or Key.OemPeriod)
        {
            e.Handled = true;
            if (toggleKeysDown.Add(e.Key))
                (cameras.Take(windows).FirstOrDefault(c => c.IsPointerOver) ?? PreviewCamera ?? cameras[0])
                    .ModelView(e.Key,e.KeyModifiers == KeyModifiers.Control);
            return true;
        }
        string? command = (e.KeyModifiers,e.Key) switch
        {
            (KeyModifiers.None,Key.Tab) => "Modelling Mode",
            _ when !ModellingMode => null,
            (KeyModifiers.Shift,Key.D) => "Duplicate and Move",
            (KeyModifiers.None,Key.G) => "Move",
            (KeyModifiers.None,Key.R) => "Rotate",
            (KeyModifiers.None,Key.S) => "Scale",
            (KeyModifiers.None,Key.E) => "Extrude",
            (KeyModifiers.None,Key.F) => "Make Edge or Triangle",
            (KeyModifiers.None,Key.L) => "Select Linked",
            (KeyModifiers.None,Key.A) => "Select All",
            (KeyModifiers.Alt,Key.A) => "Deselect",
            (KeyModifiers.None,Key.X) => "Delete",
            (KeyModifiers.None,Key.D0) => filters[0],
            (KeyModifiers.None,Key.D1) => filters[1],
            (KeyModifiers.None,Key.D2) => filters[2],
            (KeyModifiers.None,Key.D3) => filters[3],
            (KeyModifiers.None,Key.Home) => "Fit",
            (KeyModifiers.Control,Key.L) => "Select Linked",
            (KeyModifiers.Control,Key.I) => "Invert Selection",
            _ => null
        };
        if (command == null) return false;
        e.Handled = true;
        if (!toggleKeysDown.Add(e.Key) || cameras.Any(c => c.BusyEditing)) return true;
        if (ControlHistory.IsVisible) ShowShortcut(e);
        if (command is "Duplicate and Move" or "Delete" && selected.Count == 0) return true;
        if (command == "Invert Selection") SelectGroup(model,model.Items.Where(n => Allows(n) && !selected.Contains(n)).ToArray());
        else if (command is "Move" or "Rotate" or "Scale") StartTransform(command);
        else Run(command);
        return true;
    }

    // Convert the selection through its vertices. Only include complete
    // edges/faces, never every neighbour of a single selected vertex.
    void SelectComponents(string previous)
    {
        tool = "Select";
        chain.Clear();
        if (selected.Count == 0) return;
        var names = model.Vertices(selected).Select(n => n.Name).ToHashSet();
        var next = model.Items.Where(Allows).Where(n => n.Type switch
        {
            "Edge" => names.Contains(n["End1"]) && names.Contains(n["End2"]),
            "Triangle" => names.Contains(n["Node1"]) && names.Contains(n["Node2"]) && names.Contains(n["Node3"]),
            _ => names.Contains(n.Name)
        }).ToArray();
        SelectGroup(model,next,previousFilter:previous);
    }

    void ModelCommand(string command)
    {
        if (!ModellingMode) return;
        tool = "Select";
        chain.Clear();
        cameras[0].Focus();
        Draw();
        if (command == "Deselect") { SelectGroup(model,[]); return; }
        if (command == "Select Linked")
        {
            var linked = Modelling.Linked(model,selected).Where(Allows).ToArray();
            if (linked.Length == 0) { ModelHint.Text = "Select part of a rig first."; return; }
            SelectGroup(model,linked);
            return;
        }
        var nodes = selected.ToArray();
        if (command is "Extrude" or "Duplicate and Move")
        {
            BeginPlacement(command == "Extrude");
            return;
        }
        if (nodes.Length is 2 or 3 or 4 && nodes.All(n => n.Type == "Edge"))
        {
            var corners = model.Vertices(nodes);
            if (corners.Count is 3 or 4 && corners.Count <= nodes.Length+1) nodes = corners.ToArray();
        }
        if (nodes.Length == 4 && nodes.All(n => n.Type == "Node"))
        {
            var faces = Modelling.FillQuad(model,nodes);
            if (faces.Length == 0)
            {
                ModelHint.Text = "Choose four coplanar corners of an empty convex region.";
                return;
            }
            Record();
            part = XmlTarget();
            part.Items.AddRange(faces);
            selected = [.. faces];
            selectedSections.Clear(); selectedSources.Clear(); modelSelected = false; joint = null;
            show.Add("Triangle");
            if (filter != filters[0]) filter = filters[3];
            Refresh();
            return;
        }
        if (nodes.Length is not (2 or 3) || nodes.Any(n => n.Type != "Node"))
        {
            ModelHint.Text = "Select two nodes for an edge or three or four corners for a face.";
            return;
        }
        var span = nodes[1].Position - nodes[0].Position;
        static bool Invalid(V value) => !float.IsFinite(value.LengthSquared()) || value.LengthSquared() < 1e-8f;
        if (Invalid(span) || nodes.Length == 3 && Invalid(V.Cross(span,nodes[2].Position-nodes[0].Position)))
        {
            ModelHint.Text = "Separate the nodes or choose three that form a triangle.";
            return;
        }
        int count = part.Items.Count;
        Create(nodes.Length == 2 ? "Create Edges" : "Create Triangle",components:nodes);
        if (part.Items.Count > count && filter != filters[0])
        {
            filter = nodes.Length == 2 ? filters[2] : filters[3];
            Draw();
        }
        if (part.Items.Count == count) ModelHint.Text = "That connection already exists.";
    }

    internal sealed record Placement(Modelling.Geometry Geometry, string Before, SelectionState Selection,
        HashSet<string> Visibility, int PartCount);

    void BeginPlacement(bool extrude)
    {
        var source = selected.Where(n => n.Type != "CenterOfMass").ToArray();
        var vertices = model.Vertices(source);
        if (vertices.Count == 0 || extrude && (source.Any(n => n.Type is not ("Node" or "Edge" or "Triangle")) ||
            vertices.Any(n => n.Type != "Node")))
        {
            ModelHint.Text = extrude ? "Select nodes, edges or triangle faces to extrude." : "Select geometry to duplicate.";
            return;
        }
        if (part.Anchor != null && vertices.Any(n => !n.IsBlock))
        {
            ModelHint.Text = "Choose an unattached layer for new geometry.";
            return;
        }

        var geometry = Modelling.BeginGeometry(model,source,extrude);
        var pending = new Placement(geometry,scene.Save(),CaptureSelection(),new(show),model.Parts.Count);
        var xml = geometry.Items.Any(n => !n.IsBlock) ? XmlTarget() : null;
        foreach (var item in geometry.Items)
        {
            if (item.IsBlock) part = AddPrimitive(item);
            else xml!.Items.Add(item);
        }
        if (xml != null) part = xml;
        if (extrude)
        {
            show.UnionWith(["Nodes","Edges"]);
            if (geometry.Items.Any(n => n.Type == "Triangle")) show.Add("Triangle");
        }
        selected = [.. geometry.Selection];
        selectedSources.Clear();
        selectedSections.Clear();
        modelSelected = false;
        joint = null;
        ResetPhysics();
        StartTransform("Move",pending);
    }

    void DiscardPlacement(Placement pending)
    {
        var added = pending.Geometry.Items.ToHashSet();
        model.Parts.RemoveRange(pending.PartCount,model.Parts.Count-pending.PartCount);
        foreach (var layer in model.Parts) layer.Items.RemoveAll(added.Contains);
        show = pending.Visibility;
        RestoreSelection(pending.Selection);
    }
}
