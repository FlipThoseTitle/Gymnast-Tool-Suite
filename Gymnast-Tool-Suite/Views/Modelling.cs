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
        var original = SceneData.Read(before).Models[scene.Models.IndexOf(owner)].Index();
        foreach (var node in initial.Keys)
        {
            var saved = original[node.Name];
            node.A = saved.A;
            node.MacroOffset = saved.MacroOffset;
            node.Orientation = saved.Orientation;
        }
        return false;
    }

    internal void ShowInvalidLink() =>
        ModelHint.Text = "Move cancelled. Connected nodes must be separated by a finite distance.";

    void ModelStatus()
    {
        ModelHint.Text = null;
        if (!ModellingMode) return;
        if (tool == "Extrude" && (chain.Count != 1 || selected.Count != 1 || !selected.Contains(chain[0])))
        {
            tool = "Select";
            chain.Clear();
        }
    }

    bool ModelShortcut(KeyEventArgs e)
    {
        string? command = (e.KeyModifiers,e.Key) switch
        {
            (KeyModifiers.None,Key.Tab) => "Modelling Mode",
            _ when !ModellingMode => null,
            (KeyModifiers.Shift,Key.D) => "Duplicate",
            (KeyModifiers.None,Key.G) => "Move",
            (KeyModifiers.None,Key.R) => "Rotate",
            (KeyModifiers.None,Key.S) => "Scale",
            (KeyModifiers.None,Key.E) => "Extrude",
            (KeyModifiers.None,Key.F) => "Make Edge or Triangle",
            (KeyModifiers.None,Key.L) => "Select Linked",
            (KeyModifiers.None,Key.A) => "Select All",
            (KeyModifiers.Alt,Key.A) => "Deselect",
            (KeyModifiers.None,Key.X) => "Delete",
            (KeyModifiers.None,Key.D0 or Key.NumPad0) => filters[0],
            (KeyModifiers.None,Key.D1 or Key.NumPad1) => filters[1],
            (KeyModifiers.None,Key.D2 or Key.NumPad2) => filters[2],
            (KeyModifiers.None,Key.D3 or Key.NumPad3) => filters[3],
            (KeyModifiers.None,Key.OemPeriod) => "Fit",
            _ => null
        };
        if (command == null) return false;
        e.Handled = true;
        if (!toggleKeysDown.Add(e.Key) || cameras.Any(c => c.BusyEditing)) return true;
        if (ControlHistory.IsVisible) ShowShortcut(e);
        if (command is "Duplicate" or "Delete" && selected.Count == 0) return true;
        if (command is "Move" or "Rotate" or "Scale") StartTransform(command);
        else Run(command);
        return true;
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
            var linked = Modelling.Linked(model,selected);
            if (linked.Length == 0) { ModelHint.Text = "Select part of a rig first."; return; }
            SelectGroup(model,linked);
            return;
        }
        var nodes = selected.ToArray();
        if (command == "Extrude")
        {
            if (nodes.Length != 1 || nodes[0].Type != "Node" || part.Anchor != null)
            {
                ModelHint.Text = "Select one ordinary node on an unattached layer to extrude.";
                return;
            }
            tool = "Extrude";
            chain.Add(nodes[0]);
            Draw();
            return;
        }
        if (nodes.Length is not (2 or 3) || nodes.Any(n => n.Type != "Node"))
        {
            ModelHint.Text = "Select two nodes for an edge or three for a triangle.";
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
        Create(nodes.Length == 2 ? "Create Edges" : "Create Triangle");
        if (part.Items.Count == count) ModelHint.Text = "That connection already exists.";
    }

    internal void PlaceExtrusion(V point)
    {
        if (!ModellingMode || tool != "Extrude" || chain.Count != 1 || !part.Items.Contains(chain[0])) return;
        if (scene.Ground) point.Y = Math.Max(0,point.Y);
        if (!float.IsFinite(V.DistanceSquared(point,chain[0].Position)) || V.DistanceSquared(point,chain[0].Position) < 1e-8f)
        {
            ModelHint.Text = "Click away from the starting node. Esc cancels.";
            return;
        }
        var (node,edge) = Modelling.Extrude(model,chain[0],point);
        Record();
        part.Items.AddRange([node,edge]);
        show.UnionWith(["Nodes","Edges"]);
        selected = [node];
        joint = null;
        chain.Clear();
        tool = "Select";
        Refresh();
    }
}
