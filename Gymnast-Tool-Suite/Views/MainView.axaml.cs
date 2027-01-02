global using Avalonia.VisualTree;
global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Media;
global using Avalonia.Input;
global using Avalonia.Layout;
global using Avalonia.Threading;
using System.Threading.Tasks;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView : UserControl
{
    internal SceneData scene = new();
    internal Model model;
    internal Part part;
    internal ElementSelection selected = [];
    // Keep the actual element independently of the current selection and its name.
    (Model owner, Element item)? followTarget;
    internal (Model owner, Element[] points)? FollowPoints { get; private set; }

    void RefreshFollow()
    {
        FollowPoints = null;
        if (followTarget is { } target)
        {
            if (scene.Models.Contains(target.owner) && target.owner.Items.Contains(target.item) &&
                target.owner.Vertices([target.item]).ToArray() is { Length: > 0 } points)
                FollowPoints = (target.owner, points);
            else followTarget = null;
        }
        var button = buttons["Follow"];
        button.IsEnabled = followTarget != null || selected.Count == 1;
        if (followTarget is { } current) Hints.Set(button,$"Following {current.item.Name}","Click to stop following this object.");
        else Hints.Tool(button,"Follow");
    }

    internal Element? joint;
    internal V Pivot(HashSet<Element> points) => tool == "Rotate" && joint != null && points.Contains(joint)
        ? joint.Position : points.Aggregate(V.Zero, (sum, n) => sum + n.Position) / points.Count;
    internal List<Element> chain = [];
    internal string tool = "Select";
    internal int onion;
    internal bool onionKeysOnly;
    internal SunDirection sun;
    internal HashSet<string> show = ["Nodes", "Edges", "Origin Axis", "Center of Mass", "Triangle", "Capsule", "Grid", "Shadow"];
    internal HashSet<int> interval = [];
    readonly Viewport[] cameras;
    readonly Timeline timeline;
    bool looping = true;
    internal bool AutoKey;
    internal void CommitPose(Part source)
    {
        if (ModellingMode || !source.Tracks.Any()) return;
        if (AutoKey || source.Keys.ContainsKey(scene.Frame)) source.Key(scene.Frame);
        else if (source.Samples.TryGetValue(scene.Frame,out var sample) && sample.Curve == Interpolation.Fixed)
        {
            foreach (var node in source.Tracks) sample.Points[node.Name] = node.Position;
            sample.Rotation = source.Primitive?.Rotation;
        }
    }
    internal ScrollViewer Scroll => Roll;
    readonly TextBlock range = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox end = new() { Width = 65, Height = 22, BorderThickness = new(1), BorderBrush = Brushes.DimGray, Background = Brushes.White, VerticalContentAlignment = VerticalAlignment.Center, Padding = new(5, 0) };
    static Avalonia.Controls.Shapes.Path TransportIcon(string path, IBrush? color = null) =>
        new() { Data = Geometry.Parse(path), Fill = color ?? Brushes.Black };
    readonly Control playIcon = TransportIcon("M0 0L8 5L0 10Z");
    readonly Control pauseIcon = TransportIcon("M0 0H3V10H0Z M6 0H9V10H6Z");
    readonly Button play = new();
    string? file;
    string saved;
    int windows = 1;
    bool closing;
    Window Owner => (Window)TopLevel.GetTopLevel(this)!;
    static Button Btn(string name, Action click)
    {
        Button b = new() { Content = name, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; b.Click += (_, _) => click(); return b;
    }
    public MainView()
    {
        InitializeComponent();
        saved = scene.Save(); model = scene.Models[0]; part = model.Parts[0];
        cameras = [new(this, 0), new(this, 1), new(this, 2), new(this, 3)];
        Roll.Content = timeline = new(this);
        TreeScroll.ContextRequested += (_, e) =>
        {
            if (e.Handled) return;
            e.Handled = true;
            var menu = new ContextMenu();
            HierarchyActions(menu);
            menu.Open(TreeScroll);
        };
        Hints.Set(AddModel,"Add a Model","Start a separate model in this scene.");
        Hints.Set(ClearSearch,"Clear the Filter","Show all names and types in the hierarchy again.");
        Hints.Set(AddLayer,"Add to the Timeline","Select a model file, cube or trapezoid in the hierarchy, then click here to add its timeline row.");
        Hints.Set(SmoothOption,"Smoother Playback","Preview extra poses between frames. Your keyframes stay the same.");
        Hints.Set(GroundOption,"Ground Collision","Simulated objects with Collisible on land on an infinite floor at Y = 0. Animation keys can still go below it.");
        Hints.Set(GravityField,"Gravity","Set how strongly objects fall. Use 0 for no gravity, 980 for Earth, or 1440 for Vector-Unity in cm/s².");
        InitializePhysics(); BuildMenu(); Toolbar(); LayoutViews(1);
        AddModel.Click += (_, _) => { Record(); model = new() { Name = Model.Unique(scene.Models.Select(x => x.Name).ToHashSet(), "Model ") }; scene.Models.Add(model); ResetPhysics(); SetActive(model, model.Parts[0]); };
        play.Click += (_, _) => Play();
        InitializeFrameClock();
        end.LostFocus += (_, _) => { if (Arithmetic.Integer(end.Text, out int n) && n >= 0 && n <= 100000 && n >= scene.Models.SelectMany(m => m.Parts).Select(p => Math.Max(0,p.LastFrame)).DefaultIfEmpty().Max() && n != scene.End) { Record(); scene.End = n; timeline.Resize(); ResetPhysics(); Seek(Math.Min(n, scene.Frame)); } end.Text = scene.End.ToString(); };
        end.KeyDown += (_, e) => { if (e.Key == Key.Enter) cameras[0].Focus(); };
        void ShowHint() => SearchHint.IsVisible = string.IsNullOrEmpty(Search.Text) && !Search.IsFocused;
        Search.TextChanged += (_, _) => { ShowHint(); searchFolded.Clear(); Hierarchy(false); };
        Search.GotFocus += (_, _) => ShowHint();
        Search.LostFocus += (_, _) => ShowHint();
        ClearSearch.Click += (_, _) => Search.Text = "";
        Roll.AddHandler(PointerWheelChangedEvent, timeline.Wheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Roll.ScrollChanged += (_, _) => RequestFrame(timeline);
        AddLayer.Click += (_, _) => Layer(part);
        Button Icon(string path, string hint, Action action, IBrush? color = null, string actionHint = "")
        {
            var button = Btn("", action);
            button.Content = TransportIcon(path, color);
            Hints.Set(button,hint,actionHint);
            return button;
        }
        InitializePlaybackSpeed();
        play.Content = playIcon;
        var repeat = TransportIcon("M1 8V6Q1 3 4 3H11V0L16 4L11 8V5H4Q3 5 3 6V8Z M15 8V10Q15 13 12 13H5V16L0 12L5 8V11H12Q13 11 13 10V8Z");
        repeat.Width = repeat.Height = 16;
        var loop = new Button { Content = repeat, Padding = new(0) };
        loop.Classes.Add("motionTool");
        void UpdateLoop()
        {
            loop.Classes.Set("active",looping);
            repeat.Fill = looping ? Brush.Parse("#145799") : Brushes.Black;
            Hints.Set(loop,looping ? "Looping Is On" : "Looping Is Off",
                looping ? "Click to stop playback at the last frame." : "Click to restart automatically after the last frame.");
        }
        loop.Click += (_, _) =>
        {
            looping = !looping;
            if (Playing) StartPlayback();
            UpdateLoop();
        };
        UpdateLoop();
        var auto = new Button();
        void ShowAuto()
        {
            auto.Content = TransportIcon("M8 0L16 8L8 16L0 8Z", AutoKey ? Brushes.Crimson : Brushes.Gray);
            Hints.Set(auto,AutoKey ? "Auto Key Is On" : "Auto Key Is Off",
                AutoKey ? "Editing a pose adds or updates a keyframe here. Click to turn this off."
                    : "Edits update existing keys. Press I to add a missing keyframe, or click here to add keys automatically.");
        }
        auto.Click += (_, _) => { AutoKey = !AutoKey; ShowAuto(); };
        ShowAuto();
        var endLabel = new TextBlock { Text = "End", VerticalAlignment = VerticalAlignment.Center };
        DragNumber(endLabel, () => scene.End, n =>
        {
            int last = scene.Models.SelectMany(m => m.Parts).Select(p => Math.Max(0,p.LastFrame)).DefaultIfEmpty().Max();
            scene.End = Math.Max(last, (int)n); end.Text = scene.End.ToString();
            timeline.Resize(); if (scene.Frame > scene.End) Seek(scene.End);
        }, () => { ResetPhysics(); timeline.Follow(); }, .2, 0, 100000, true, Record);
        Hints.Set(endLabel,"Last Frame","Drag left or right to change where playback ends.");
        Hints.Set(end,"Last Frame","Enter where playback should stop. It can’t end before the last recorded pose.");
        InitializeIntervalControls();
        InitializeMotionTools();
        InitializeAutoPhysics();
        Transport.Children.AddRange([
            Icon("M0 0H2V10H0Z M3 5L11 0V10Z", "Previous Frame (Left Arrow)", () => Run("Prev"), actionHint: "Press Shift + Left Arrow to jump to the previous keyframe."),
            play,
            Icon("M0 0L8 5L0 10Z M9 0H11V10H9Z", "Next Frame (Right Arrow)", () => Run("Next"), actionHint: "Press Shift + Right Arrow to jump to the next keyframe."),
            speedLabel, loop, Divider(), endLabel, end, Divider(),
            Icon("M6 6A4.5 4.5 0 1 1 9 9L7 11H5V13H3V15H0V12Z M9 5A1.5 1.5 0 1 0 12 5A1.5 1.5 0 1 0 9 5Z",
                 "Set or Remove Keyframes (I)", () => Run("Key"), Brush.Parse("#007FC6"),
                 "Add missing keys on the selected frames or the current frame. If every target frame already has a key, this removes those keys."), auto,
            ragdollButton, interpolationField, Divider(), intervalButton, stretchButton, Divider(), supportButton, detectButton, Divider(),
            Icon("M0 0H5V2H2V5H0Z M14 0H9V2H12V5H14Z M0 14H5V12H2V9H0Z M14 14H9V12H12V9H14Z", "Frame All (G)", Fit, actionHint: "Zoom to fit the whole scene in view."),
            Divider(), range]);
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                InstallTransformInput(window);
                window.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    if (e.Handled && ModellingMode) return;
                    if (e.Source is Visual source && (Views.IsVisualAncestorOf(source) || TreeScroll.IsVisualAncestorOf(source)
                        || Fields.IsVisualAncestorOf(source) || source == AddModel))
                        timeline.EditingKeys = false;
                    if (window.FocusManager?.GetFocusedElement() is TextBox box && e.Source is Visual v && v != box && !box.IsVisualAncestorOf(v))
                        cameras[0].Focus();
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
                window.AddHandler(KeyDownEvent, Shortcut, Avalonia.Interactivity.RoutingStrategies.Tunnel);
                window.AddHandler(KeyUpEvent, ReleaseShortcut, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
                window.Deactivated += (_, _) => { spaceDown = false; toggleKeysDown.Clear(); };
                window.Closing += async (_, e) => { if (closing || !Dirty()) return; e.Cancel = true; if (await Confirm()) { closing = true; window.Close(); } };
                UpdateTitle();
            }
        };
        Refresh();
    }
    void UpdateTitle() { if (TopLevel.GetTopLevel(this) is Window w) w.Title = $"{Path.GetFileName(file) ?? "Untitled"}   —   Gymnast Tool Suite"; }
    bool Dirty() => scene.Save() != saved;
    internal void LayoutViews(int count)
    {
        windows = count; Views.Children.Clear(); Views.ColumnDefinitions = new(count == 1 ? "*" : "*,*"); Views.RowDefinitions = new(count == 4 ? "*,*" : "*");
        for (int i = 0; i < count; i++) { var v = cameras[i]; Grid.SetRow(v, i / 2); Grid.SetColumn(v, i % 2); Views.Children.Add(v); }
        Draw();
    }
    internal long Revision { get; private set; }
    internal void Draw()
    {
        SyncMotionTools();
        SyncAutoPhysics();
        ResetTween();
        sampled.Clear();
        renderIndexes.Clear();
        RefreshFollow();
        ModelHint.Text = LiveTransform?.Guidance ?? (ModellingMode && tool == "Select"
            ? $"1 Nodes   2 Edges   3 Faces   ·   {selected.Count} selected   ·   G Move   R Rotate   S Scale   E Extrude   F Fill"
            : null);
        bool Active(string n) => n == "Modelling Mode" && ModellingMode || n == "Auto Physics" && AutoOpen || n == "Onion Keys" && onionKeysOnly || n == "Follow" && followTarget != null || filter == n || show.Contains(n) || tool == n || skins[onion] == n || layouts[windows / 2] == n || n == "Onion Skin" && onion != 0;
        foreach (var (n, b) in buttons) b.Classes.Set("active", Active(n));
        foreach (var (n, b) in checks) b.IsChecked = Active(n);
        timeline.ReleaseGrid(); UpdateRange(); UpdateFrame();
    }
    void UpdateFrame()
    {
        Revision++;
        for (int i = 0; i < windows; i++) pendingFrames.Add(cameras[i]);
        RequestFrame(timeline);
    }
    internal void UpdateRange()
    {
        SyncIntervalControls();
        if (StaleAuto) SyncAutoPhysics();
        SyncMotionTools();
        range.Text = interval.Count == 0 ? "" : interval.Max() - interval.Min() + 1 == interval.Count ? $"Range  {interval.Min()}–{interval.Max()}  ({interval.Count})" : $"{interval.Count} frames selected";
    }
    internal void Refresh() => RefreshPanels(true);
    void RefreshPanels(bool changed, bool reveal = true)
    {
        if (changed) foreach (var m in scene.Models) m.UpdateCenters();
        if (changed) { ResetPhysics(); ClearTrails(); foreach (var c in cameras) c.ResetGhosts(); }
        end.Text = scene.End.ToString();
        Inspect(); Hierarchy(reveal, selectionOnly: !changed); timeline.Resize(); Draw(); UpdateTitle();
    }
    internal void Activate(Model m, Part p, Element? e = null, bool add = false, bool selectSource = false)
    {
        var before = CaptureSelection();
        SetActive(m, p, e, add, selectSource);
        RememberSelection(before);
    }

    void SetActive(Model m, Part p, Element? e = null, bool add = false, bool selectSource = false)
    {
        selectedSections.Clear(); selectedSources.Clear();
        if (selectSource) selectedSources.Add(p);
        modelSelected = false;
        joint = null;
        if (m != model || !add) selected.Clear();
        if (m != model || p != part) chain.Clear();
        model = m; part = p;
        if (e == null && !selectSource) e = p.Primitive;
        if (e != null && !selected.Add(e) && add) selected.Remove(e);
        if (selected.LastOrDefault() is { } remaining) part = m.Parts.First(source => source.Items.Contains(remaining));
        RefreshPanels(false);
    }
    void Restore(SceneData data)
    {
        visibleRows.Clear(); ClearTrails(); expanded.Clear(); folded.Clear(); Search.Text = "";
        foreach (var camera in cameras) camera.ResetGhosts();
        scene = data; ResetPhysics(); interval.Clear(); chain.Clear(); rangeAnchor = null; SetActive(scene.Models[0], scene.Models[0].Parts[0]);
    }
    internal void Fit() { for (int i = 0; i < windows; i++) cameras[i].Fit(); Draw(); }
    internal void Layer(Part p) { if (!p.Tracks.Any()) return; if (!p.Layer) { Record(); p.Layer = true; } Refresh(); }
    internal const string BakeRagdollCommand = "Bake Ragdoll to Keyframes";
    internal bool CanBakeRagdoll => Mode == PhysicsMode.Precomputed && interval.Count > 0 &&
        (part.Primitive is { } block ? part.Layer && block.F("Fixed",1)==0 :
            part.Nodes.Any() && interval.Overlaps(part.Ragdoll));

    async Task KeyPose(bool bakeRagdoll = false)
    {
        if (!bakeRagdoll && PreviewingTween) { ApplyTween(); return; }
        if (bakeRagdoll ? !CanBakeRagdoll : !part.Tracks.Any()) return;
        Stop();
        int[] frames = interval.Count == 0 ? [scene.Frame] : interval.Order().ToArray();
        if (!bakeRagdoll && frames.All(part.Keys.ContainsKey)) { DeleteKeys(frames); return; }
        var targets = frames.Where(i => bakeRagdoll ? part.Primitive != null || part.Ragdoll.Contains(i) : !part.Keys.ContainsKey(i)).ToArray();
        var bakedFrames = new HashSet<int>();
        if (bakeRagdoll || Mode == PhysicsMode.Precomputed && part.Primitive != null) bakedFrames.UnionWith(targets);
        else if (Mode == PhysicsMode.Precomputed)
        {
            // A ragdoll overrides even a key on its final frame. The next key
            // on this layer ends the hold or the interpolation from that pose.
            var ragdoll = part.Ragdoll.Order().ToArray();
            int next = 0;
            foreach (int frame in targets)
            {
                while (next < ragdoll.Length && ragdoll[next] <= frame) next++;
                if (next == 0) continue;
                int left = part.LeftIndex(frame);
                if (left < 0 || part.Keys.Keys[left] <= ragdoll[next-1])
                    bakedFrames.Add(frame);
            }
        }
        Simulation.Cache? cache = null;
        if (bakedFrames.Count > 0)
        {
            var source = part;
            var pending = calculation ?? throw new InvalidOperationException("Physics calculation is unavailable.");
            await pending;
            // A new bake or layer switch invalidates this request.
            if (pending != calculation || source != part || !predictions.TryGetValue(model,out cache)) return;
        }
        // Sample the whole selection before any insertion changes curves or invalidates physics.
        var poses = targets.Select(i =>
        {
            var baked = bakedFrames.Contains(i) ? BakedPose(model,cache!,i) : null;
            var points = part.Tracks.ToDictionary(node => node.Name, node => baked?[node.Name] ?? node.Position);
            if (baked == null && i != scene.Frame) part.Sample(i, points);
            int left = part.LeftIndex(i);
            return (i, pose: new Pose
            {
                Points = points,
                Rotation = part.Primitive is not { } block ? null :
                    cache != null && cache.Blocks.ContainsKey(block.Name) ? cache.Rotation(block.Name,i,0) :
                    i == scene.Frame ? block.Rotation : part.RotationAt(i),
                Flag = part.Keys.GetValueOrDefault(i)?.Flag ?? 1,
                Curve = part.Samples.GetValueOrDefault(i)?.Curve ?? (left < 0 ? Interpolation.Step : part.Keys.Values[left].Curve)
            });
        }).ToArray();
        Record();
        if (part.Primitive is { } primitive && cache != null && cache.Blocks.TryGetValue(primitive.Name,out var track))
            part.PhysicsStart ??= track[0];
        foreach (var (i, pose) in poses) part.PutKey(i,pose);
        if (bakeRagdoll)
        {
            part.Ragdoll.ExceptWith(targets);
            // A ragdoll selection can include moving obstacles on other models.
            // A direct bake on a primitive affects only that selected layer.
            if (part.Primitive == null)
                foreach (var (owner,simulation) in predictions)
                    foreach (var layer in owner.Parts)
                    {
                        if (!layer.Layer || layer.Primitive is not { } block || block.F("Fixed",1)!=0 ||
                            !simulation.Blocks.TryGetValue(block.Name,out var motion)) continue;
                        layer.PhysicsStart ??= motion[0];
                        foreach (int f in targets)
                            layer.PutKey(f,new Pose { Flag = 1, Rotation = motion[f].Rotation,
                                Points = new() { [block.Name] = motion[f].Position } });
                    }
        }
        part.Layer = true;
        if (cache != null) Seek(scene.Frame);
        Refresh();
    }
    internal void DeleteKeys(IEnumerable<int> frames, bool clearSamples = false)
    {
        var keys = frames.Where(part.Keys.ContainsKey).OrderDescending().ToArray();
        if (keys.Length == 0 && (!clearSamples || part.Samples.Count == 0)) return;
        Record();
        if (clearSamples) { part.Samples.Clear(); part.Fulcrums.Clear(); }
        foreach (int i in keys) { part.ReleaseCurveGuards(i); part.Keys.Remove(i); }
        if (part.LastFrame < 0) part.PhysicsStart = null;
        Seek(scene.Frame);
        Refresh();
    }
    // Share the evaluated animation pose between all open viewports.
    // Seeking updates positions without changing the element lookup tables.
    readonly Dictionary<Model, Dictionary<string, Element>> renderIndexes = [];
    internal Dictionary<string, Element> RenderIndex(Model m) =>
        renderIndexes.TryGetValue(m, out var items) ? items : renderIndexes[m] = m.Index();
    readonly Dictionary<Model, Dictionary<string, V>> sampled = [];
    internal Dictionary<string, V> Positions(Model m) => DisplayPose(m);
    internal void Seek(int n, bool playback = false)
    {
        bool sweep = playback && n > scene.Frame;
        previewBlend = 0;
        scrubTarget = null;
        scene.Frame = Math.Clamp(n, 0, scene.End);
        if (interval.Count == 0) SyncIntervalControls();
        SyncSupportButtons();
        foreach (var m in scene.Models)
        {
            if (!sampled.TryGetValue(m, out var buffer)) sampled[m] = buffer = new();
            bool interpolate = Mode == PhysicsMode.Off && m.Parts.Any(p => p.Interpolating(scene.Frame));
            bool collide = Mode == PhysicsMode.Off && (barriers.ContainsKey(m) || interpolate);
            var before = collide && sweep ? m.Positions() : null;
            m.Apply(scene.Frame, buffer);
            if (!sweep && simulations.TryGetValue(m,out var simulation))
                simulation.ResetMotion(buffer,playback ? null : scene.Frame);
            if (collide)
            {
                if (interpolate || sweep) SolvePose(m,buffer,before);
                else BlockPose(m,buffer,before);
                foreach (var point in m.Items.Where(e => e.Point && e.Position != buffer[e.Name])) point.Position = buffer[point.Name];
            }
        }
        ResetTween();
        if (Playing) timeline.Follow();
        foreach (var (key, editor) in coordinates)
            if (!editor.IsFocused) editor.Text = CommonValue(selected,key) ?? "";
        UpdateFrame();
    }
    internal void Stop()
    {
        if (!Playing) return;
        Playing = false; previewBlend = 0;
        nextSample = double.PositiveInfinity;
        play.Content = playIcon; Draw();
    }
    void Play()
    {
        if (Playing) { Stop(); Inspect(); return; }
        FinishScrub();
        if (!looping && scene.Frame == scene.End) { Seek(0); timeline.Follow(); }
        play.Content = pauseIcon;
        StartPlayback();
    }
    readonly Queue<string> shortcuts = new(10);
    void ShowShortcut(KeyEventArgs e)
    {
        var modifiers = e.KeyModifiers;
        var label = (modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl + " : "")
                  + (modifiers.HasFlag(KeyModifiers.Alt) ? "Alt + " : "")
                  + (modifiers.HasFlag(KeyModifiers.Shift) ? "Shift + " : "")
                  + (modifiers.HasFlag(KeyModifiers.Meta) ? "Meta + " : "")
                  + (e.Key is >= Key.D1 and <= Key.D7 ? e.Key.ToString()[1..] : e.Key.ToString());
        if (shortcuts.Count == 10) shortcuts.Dequeue();
        shortcuts.Enqueue(label);
        ControlHistory.Text = string.Join("\n", shortcuts);
    }

    bool spaceDown;
    readonly HashSet<Key> toggleKeysDown = [];
    void ReleaseShortcut(object? sender, KeyEventArgs e)
    {
        toggleKeysDown.Remove(e.Key);
        UpdatePrecision(e,false);
        if (e.Key != Key.Space || !spaceDown) return;
        spaceDown = false;
        // Buttons also handle Space on release, even if we consumed the press.
        e.Handled = true;
    }

    void Shortcut(object? sender, KeyEventArgs e)
    {
        if (TransformKey(e)) return;
        if (cameras.FirstOrDefault(c => c.EditingTrail) is { } editing)
        {
            if (e.Key == Key.Escape) editing.FinishTrail(false);
            e.Handled = true;
            return;
        }
        if (cameras.FirstOrDefault(c => c.MovingPreview) is {} movingPreview)
        {
            if (e.Key == Key.Escape) movingPreview.FinishPreviewMove(false);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && AutoOpen) { CloseAuto(); e.Handled = true; return; }
        if (e.Key == Key.Escape && PreviewingTween) { CancelTween(); e.Handled = true; return; }
        if (cameras.Any(c => c.CancelIntervalDrag(e.Key)) || timeline.CancelStretch(e.Key)) { e.Handled = true; return; }
        if (pivotChoice != null)
        {
            e.Handled = true;
            if (e.Key == Key.Escape) pivotChoice.TrySetResult((false, null));
            else if (e.Key == Key.Enter) pivotChoice.TrySetResult((true, null));
            return;
        }
        if (TweenAmount.IsKeyboardFocusWithin && e.Key is Key.Left or Key.Right && e.KeyModifiers == KeyModifiers.None)
        {
            TweenAmount.Value = Math.Clamp(TweenAmount.Value + (e.Key == Key.Left ? -1 : 1),-100,100);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Space && spaceDown) { e.Handled = true; return; }
        if (e.Source is Visual source && (source is TextBox || source.FindAncestorOfType<TextBox>() != null)) return;
        if (ModellingMode && cameras.Any(c => c.BusyEditing)) { e.Handled = true; return; }
        if (ModelShortcut(e)) return;
        if (ModellingMode && e.Key is Key.Q or Key.W or Key.E or Key.R) return;
        if (ModellingMode && e.Key is Key.Left or Key.Right or Key.Space or Key.I) { e.Handled = true; return; }
        if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.Left or Key.Right)
        {
            e.Handled = true;
            Stop();
            FinishScrub();
            var (left,right) = part.TweenNeighbors(scene.Frame);
            int key = e.Key == Key.Left ? left : right;
            if (key >= 0 && key < part.Keys.Count)
            {
                Seek(part.Keys.Keys[key]);
                timeline.Follow();
            }
            return;
        }
        if (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift)
        {
            int index = e.Key switch
            {
                >= Key.D1 and <= Key.D7 => e.Key - Key.D1,
                >= Key.NumPad1 and <= Key.NumPad7 => e.Key - Key.NumPad1,
                _ => -1
            };
            if (index >= 0)
            {
                e.Handled = true;
                if (!toggleKeysDown.Add(e.Key)) return;
                if (ControlHistory.IsVisible) ShowShortcut(e);
                Run(e.KeyModifiers == KeyModifiers.Shift ? displayTools[index] : modes[4+index]);
                return;
            }
        }
        if (e.Key is Key.F or Key.C && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = true;
            if (!toggleKeysDown.Add(e.Key)) return;
            bool collision = e.Key == Key.C;
            var targets = selected.Where(item => item.Point || item.Type == "Edge" ||
                (collision && item.Type is "Muscle" or "Triangle" or "Capsule")).ToArray();
            if (targets.Length == 0) return;
            if (ControlHistory.IsVisible) ShowShortcut(e);
            Record();
            string attribute = collision ? "Collisible" : "Fixed";
            bool allEnabled = targets.All(item => collision ? Floor.Enabled(item) : item["Fixed"] == "1");
            foreach (var item in targets) item[attribute] = allEnabled ? "0" : "1";
            Refresh();
            return;
        }
        if (e.Key == Key.Space)
        {
            if (e.KeyModifiers != KeyModifiers.None) return;
            spaceDown = true;
        }
        string? action = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? e.Key switch
        {
            Key.S => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "Save As…" : "Save",
            Key.O => "Open…",
            Key.T => "Stretch Interval",
            Key.N => "New Scene",
            Key.Z => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "Redo" : "Undo",
            Key.Y => "Redo",
            Key.X => "Cut",
            Key.C => "Copy",
            Key.V => "Paste",
            Key.D => "Duplicate",
            Key.A => "Select All",
            _ => null
        } :
            e.Key switch { Key.Escape or Key.Enter or Key.Q => "Select", Key.H when e.KeyModifiers == KeyModifiers.None => "Toggle Visibility", Key.W => "Move", Key.E => "Rotate", Key.R => "Scale", Key.Delete => "Delete", Key.G => "Fit", Key.I => "Key", Key.Space => "Play", Key.Left => "Prev", Key.Right => "Next", _ => null };
        if (action == null) return;
        e.Handled = true;
        if (timeline.EditingKeys && action is "Cut" or "Copy" or "Paste" or "Duplicate" or "Delete")
        {
            // Even an empty cell must never fall through to a destructive scene command.
            if (timeline.EditKeys(action) && ControlHistory.IsVisible) ShowShortcut(e);
            return;
        }
        bool available = action switch
        {
            "Undo" => undo.Count > 0,
            "Redo" => redo.Count > 0,
            "Cut" or "Copy" or "Duplicate" => selected.Count > 0,
            "Toggle Visibility" or "Delete" => modelSelected || selectedSources.Count > 0 || selected.Count > 0,
            "Paste" => clipboard.Count > 0,
            "Select All" => model.Items.Any(Allows),
            _ => true
        };
        if (!available) return;
        if (ControlHistory.IsVisible) ShowShortcut(e);
        Run(action);
    }
}
