global using Avalonia.VisualTree;
global using Avalonia;
global using Avalonia.Controls;
global using Avalonia.Media;
global using Avalonia.Input;
global using Avalonia.Layout;
global using Avalonia.Threading;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView : UserControl
{
    internal SceneData scene = new();
    internal Model model;
    internal Part part;
    internal HashSet<Element> selected = [];
    internal Element? joint;
    internal V Pivot(HashSet<Element> points) => tool == "Rotate" && joint != null && points.Contains(joint)
        ? joint.Position : points.Aggregate(V.Zero, (sum, n) => sum + n.Position) / points.Count;
    internal List<Element> chain = [];
    internal string tool = "Select";
    internal int onion;
    internal SunDirection sun;
    internal HashSet<string> show = ["Nodes", "Edges", "Origin Axis", "Center of Mass", "Triangle", "Capsule", "Grid", "Shadow"];
    internal HashSet<int> interval = [];
    readonly Viewport[] cameras;
    readonly Stack<string> undo = new(), redo = new();
    readonly Timeline timeline;
    readonly DispatcherTimer timer = new(DispatcherPriority.Render);
    PlaybackAlarm? alarm;
    readonly System.Diagnostics.Stopwatch playback = new();
    internal bool Playing => playback.IsRunning;
    int firstFrame;
    bool looping = true;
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
        BuildMenu(); Toolbar(); LayoutViews(1);
        AddModel.Click += (_, _) => { Record(); model = new() { Name = Model.Unique(scene.Models.Select(x => x.Name).ToHashSet(), "Model ") }; scene.Models.Add(model); Activate(model, model.Parts[0]); };
        play.Click += (_, _) => Play();
        timer.Tick += (_, _) => Advance();
        DetachedFromVisualTree += (_, _) => Stop();
        end.LostFocus += (_, _) => { if (int.TryParse(end.Text, out int n) && n >= 0 && n <= 100000 && n >= scene.Models.SelectMany(m => m.Parts).Select(p => p.Keys.Count == 0 ? 0 : p.Keys.Keys[^1]).DefaultIfEmpty().Max() && n != scene.End) { Record(); scene.End = n; timeline.Resize(); Seek(Math.Min(n, scene.Frame)); } end.Text = scene.End.ToString(); };
        end.KeyDown += (_, e) => { if (e.Key == Key.Enter) cameras[0].Focus(); };
        void ShowHint() => SearchHint.IsVisible = string.IsNullOrEmpty(Search.Text) && !Search.IsFocused;
        Search.TextChanged += (_, _) => { ShowHint(); searchFolded.Clear(); Hierarchy(false); };
        Search.GotFocus += (_, _) => ShowHint();
        Search.LostFocus += (_, _) => ShowHint();
        ClearSearch.Click += (_, _) => Search.Text = "";
        Roll.AddHandler(PointerWheelChangedEvent, timeline.Wheel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Roll.ScrollChanged += (_, _) => timeline.InvalidateVisual();
        AddLayer.Click += (_, _) => Layer(part);
        Button Icon(string path, string hint, Action action, IBrush? color = null)
        {
            var button = Btn("", action);
            button.Content = TransportIcon(path, color);
            ToolTip.SetTip(button, hint);
            return button;
        }
        ToolTip.SetTip(play, "Play / pause (Space)");
        play.Content = playIcon;
        var repeat = TransportIcon("M1 8V6Q1 3 4 3H11V0L16 4L11 8V5H4Q3 5 3 6V8Z M15 8V10Q15 13 12 13H5V16L0 12L5 8V11H12Q13 11 13 10V8Z");
        var loop = new Button { Content = repeat };
        void UpdateLoop()
        {
            loop.Background = looping ? Brush.Parse("#C5D9F5") : Brushes.Transparent;
            repeat.Fill = looping ? Brush.Parse("#145799") : Brushes.Black;
            ToolTip.SetTip(loop, looping ? "Loop playback is on" : "Loop playback is off");
        }
        loop.Click += (_, _) =>
        {
            looping = !looping;
            if (Playing) { firstFrame = scene.Frame; playback.Restart(); }
            UpdateLoop();
        };
        UpdateLoop();
        var endLabel = new TextBlock { Text = "End", VerticalAlignment = VerticalAlignment.Center };
        DragNumber(endLabel, () => scene.End, n =>
        {
            int last = scene.Models.SelectMany(m => m.Parts).Select(p => p.Keys.Count == 0 ? 0 : p.Keys.Keys[^1]).DefaultIfEmpty().Max();
            scene.End = Math.Max(last, (int)n); end.Text = scene.End.ToString();
            timeline.Resize(); if (scene.Frame > scene.End) Seek(scene.End);
        }, timeline.Follow, .2, 0, 100000, true, Record);
        ToolTip.SetTip(endLabel, "Drag to set the last frame");
        Transport.Children.AddRange([
            Icon("M0 0H2V10H0Z M3 5L11 0V10Z", "Previous frame (Left)", () => Run("Prev")),
            play,
            Icon("M0 0L8 5L0 10Z M9 0H11V10H9Z", "Next frame (Right)", () => Run("Next")),
            loop, Divider(), endLabel, end, Divider(),
            Icon("M6 6A4.5 4.5 0 1 1 9 9L7 11H5V13H3V15H0V12Z M9 5A1.5 1.5 0 1 0 12 5A1.5 1.5 0 1 0 9 5Z",
                 "Fill missing keys or remove keys when all frames are keyed (I)", KeyPose, Brush.Parse("#007FC6")),
            Icon("M0 0H5V2H2V5H0Z M14 0H9V2H12V5H14Z M0 14H5V12H2V9H0Z M14 14H9V12H12V9H14Z", "Frame all (F)", Fit),
            Divider(), range]);
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                window.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    if (e.Source is Visual source && (Views.IsVisualAncestorOf(source) || TreeScroll.IsVisualAncestorOf(source)
                        || Fields.IsVisualAncestorOf(source) || source == AddModel))
                        timeline.EditingKeys = false;
                    if (window.FocusManager?.GetFocusedElement() is TextBox box && e.Source is Visual v && v != box && !box.IsVisualAncestorOf(v))
                        cameras[0].Focus();
                }, Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
                window.AddHandler(KeyDownEvent, Shortcut, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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
        sampled.Clear();
        bool Active(string n) => filter == n || show.Contains(n) || tool == n || skins[onion] == n || layouts[windows / 2] == n || n == "Onion Skin" && onion != 0;
        foreach (var (n, b) in buttons) b.Classes.Set("active", Active(n));
        foreach (var (n, b) in checks) b.IsChecked = Active(n);
        timeline.ReleaseGrid(); UpdateRange(); UpdateFrame();
    }
    void UpdateFrame()
    {
        Revision++;
        for (int i = 0; i < windows; i++) cameras[i].InvalidateVisual();
        timeline.InvalidateVisual();
    }
    internal void UpdateRange()
    {
        range.Text = interval.Count == 0 ? "" : interval.Max() - interval.Min() + 1 == interval.Count ? $"Range  {interval.Min()}–{interval.Max()}  ({interval.Count})" : $"{interval.Count} frames selected";
    }
    internal void Refresh() => RefreshPanels(true);
    void RefreshPanels(bool changed, bool reveal = true)
    {
        if (changed) { ClearTrails(); foreach (var c in cameras) c.ResetGhosts(); }
        end.Text = scene.End.ToString();
        Inspect(); Hierarchy(reveal, selectionOnly: !changed); timeline.Resize(); Draw(); UpdateTitle();
    }
    internal void Activate(Model m, Part p, Element? e = null, bool add = false, bool selectSource = false)
    {
        selectedSections.Clear(); selectedSources.Clear();
        if (selectSource) selectedSources.Add(p);
        modelSelected = false;
        joint = null;
        if (m != model || !add) selected.Clear();
        if (m != model || p != part) chain.Clear();
        model = m; part = p;
        if (e != null && !selected.Add(e) && add) selected.Remove(e);
        if (selected.LastOrDefault() is { } remaining) part = m.Parts.First(source => source.Items.Contains(remaining));
        RefreshPanels(false);
    }
    internal void Record()
    {
        Stop(); undo.Push(scene.Save()); redo.Clear();
        if (undo.Count > 60) { var recent = undo.Take(50).Reverse().ToArray(); undo.Clear(); foreach (var s in recent) undo.Push(s); }
    }
    void Restore(SceneData data)
    {
        visibleRows.Clear(); ClearTrails(); expanded.Clear(); folded.Clear(); Search.Text = "";
        foreach (var camera in cameras) camera.ResetGhosts();
        scene = data; interval.Clear(); chain.Clear(); Activate(scene.Models[0], scene.Models[0].Parts[0]);
    }
    internal void Fit() { for (int i = 0; i < windows; i++) cameras[i].Fit(); Draw(); }
    internal void Layer(Part p) { if (!p.Layer) { Record(); p.Layer = true; } Refresh(); }
    void KeyPose()
    {
        Stop();
        int[] frames = interval.Count == 0 ? [scene.Frame] : interval.Order().ToArray();
        if (frames.All(part.Keys.ContainsKey)) { DeleteKeys(frames); return; }
        Record();
        // Sample the original curve before inserting any new poses.
        var missing = frames.Where(i => !part.Keys.ContainsKey(i)).Select(i =>
        {
            var points = part.Nodes.ToDictionary(node => node.Name, node => node.Position);
            if (i != scene.Frame) part.Sample(i, points);
            return (i, pose: new Pose { Points = points });
        }).ToArray();
        foreach (var (i, pose) in missing) part.Keys.Add(i, pose);
        part.Layer = true;
        Refresh();
    }
    internal void DeleteKeys(IEnumerable<int> frames)
    {
        var keys = frames.Where(part.Keys.ContainsKey).OrderDescending().ToArray();
        if (keys.Length == 0) return;
        Record();
        foreach (int i in keys) part.Keys.Remove(i);
        Seek(scene.Frame);
        Refresh();
    }
    // Share the evaluated animation pose between all open viewports.
    readonly Dictionary<Model, Dictionary<string, V>> sampled = [];
    internal Dictionary<string, V> Positions(Model m) => sampled.TryGetValue(m, out var values) ? values : m.Positions();
    internal void Seek(int n)
    {
        scene.Frame = Math.Clamp(n, 0, scene.End);
        foreach (var m in scene.Models) sampled[m] = m.Apply(scene.Frame);
        if (Playing) timeline.Follow();
        if (selected.LastOrDefault() is { Point: true } node)
            foreach (var (key, editor) in coordinates)
                if (!editor.IsFocused && editor.Text != node[key]) editor.Text = node[key];
        UpdateFrame();
    }
    internal void Stop()
    {
        if (!Playing) return;
        timer.Stop(); playback.Stop();
        alarm?.Dispose(); alarm = null;
        play.Content = playIcon; Draw();
    }
    void Play()
    {
        if (Playing) { Stop(); Inspect(); return; }
        if (!looping && scene.Frame == scene.End) { Seek(0); timeline.Follow(); }
        firstFrame = scene.Frame;
        play.Content = pauseIcon;
        alarm = PlaybackAlarm.TryCreate(Advance);
        playback.Restart();
        Schedule(1000d / scene.Fps);
    }
    void Schedule(double milliseconds)
    {
        if (alarm?.Schedule(milliseconds) == true) return;
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Math.Ceiling(milliseconds)));
        timer.Start();
    }
    void Advance()
    {
        timer.Stop();
        if (!Playing) return;
        // Aim each tick at the next absolute deadline. Late renders don't
        // accumulate drift, and elapsed time stays authoritative for looping.
        long tick = (long)(playback.Elapsed.TotalSeconds * scene.Fps);
        if (!looping && firstFrame + tick >= scene.End)
        {
            Seek(scene.End);
            Stop();
            Inspect();
            return;
        }
        int next = (int)((firstFrame + tick) % (scene.End + 1L));
        if (next != scene.Frame) Seek(next);
        double remaining = (tick + 1) * 1000d / scene.Fps - playback.Elapsed.TotalMilliseconds;
        if (Playing) Schedule(remaining);
    }
    readonly Queue<string> shortcuts = new(10);
    void ShowShortcut(KeyEventArgs e)
    {
        var modifiers = e.KeyModifiers;
        var label = (modifiers.HasFlag(KeyModifiers.Control) ? "Ctrl + " : "")
                  + (modifiers.HasFlag(KeyModifiers.Alt) ? "Alt + " : "")
                  + (modifiers.HasFlag(KeyModifiers.Shift) ? "Shift + " : "")
                  + (modifiers.HasFlag(KeyModifiers.Meta) ? "Meta + " : "")
                  + e.Key;
        if (shortcuts.Count == 10) shortcuts.Dequeue();
        shortcuts.Enqueue(label);
        ControlHistory.Text = string.Join("\n", shortcuts);
    }

    void Shortcut(object? sender, KeyEventArgs e)
    {
        if (pivotChoice != null)
        {
            e.Handled = true;
            if (e.Key == Key.Escape) pivotChoice.TrySetResult((false, null));
            else if (e.Key == Key.Enter) pivotChoice.TrySetResult((true, null));
            return;
        }
        if (e.Source is TextBox) return;
        string? action = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? e.Key switch
        {
            Key.S => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "Save as…" : "Save",
            Key.O => "Open…",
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
            e.Key switch { Key.Escape or Key.Enter or Key.Q => "Select", Key.H when e.KeyModifiers == KeyModifiers.None => "Toggle visibility", Key.W => "Move", Key.E => "Rotate", Key.R => "Scale", Key.Delete => "Delete", Key.F => "Fit", Key.I => "Key", Key.Space => "Play", Key.Left => "Prev", Key.Right => "Next", _ => null };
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
            "Toggle visibility" or "Delete" => modelSelected || selectedSources.Count > 0 || selected.Count > 0,
            "Paste" => clipboard.Count > 0,
            "Select All" => model.Items.Any(Allows),
            _ => true
        };
        if (!available) return;
        if (ControlHistory.IsVisible) ShowShortcut(e);
        Run(action);
    }
}
