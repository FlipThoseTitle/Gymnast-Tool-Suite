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
    internal double angle;
    internal HashSet<string> show = ["Nodes", "Edges", "Origin Axis", "Center of Mass", "Triangle", "Capsule", "Grid Floor", "Shadow"];
    internal HashSet<int> interval = [];
    readonly Viewport[] cameras;
    readonly Stack<string> undo = new(), redo = new();
    readonly Timeline timeline;
    readonly DispatcherTimer timer = new(DispatcherPriority.Render);
    PlaybackAlarm? alarm;
    readonly System.Diagnostics.Stopwatch playback = new();
    internal bool Playing => playback.IsRunning;
    int firstFrame;
    internal ScrollViewer Scroll => Roll;
    readonly TextBlock range = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox frame = new() { Width = 51, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBox end = new() { Width = 55 };
    readonly Button play = new() { Content = "▶ Play" };
    string? file;
    string saved;
    int windows = 1;
    bool closing;
    Window Owner => (Window)TopLevel.GetTopLevel(this)!;
    static Button Btn(string name, Action click)
    {
        Button b = new() { Content = name, VerticalAlignment = VerticalAlignment.Center }; b.Click += (_, _) => click(); return b;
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
        Search.TextChanged += (_, _) => { ShowHint(); Hierarchy(false); };
        Search.GotFocus += (_, _) => ShowHint();
        Search.LostFocus += (_, _) => ShowHint();
        ClearSearch.Click += (_, _) => Search.Text = "";
        Roll.ScrollChanged += (_, _) => timeline.InvalidateVisual();
        frame.KeyDown += (_, e) => { if (e.Key == Key.Enter) cameras[0].Focus(); };
        frame.LostFocus += (_, _) => { if (int.TryParse(frame.Text, out int n) && n != scene.Frame) { Stop(); Seek(n); timeline.Follow(); } frame.Text = scene.Frame.ToString(); };
        TextBlock Text(string s) => new() { Text = s, VerticalAlignment = VerticalAlignment.Center };
        Button Step(string icon, string hint, int delta)
        {
            var b = Btn(icon, () => { Stop(); Seek(delta == -2 ? 0 : delta == 2 ? scene.End : scene.Frame + delta); timeline.Follow(); }); ToolTip.SetTip(b, hint); return b;
        }
        ToolTip.SetTip(play, "Play / pause (Space)"); ToolTip.SetTip(frame, "Enter a frame number");
        var frameLabel = Text("Frame"); var endLabel = Text("End");
        DragNumber(frameLabel, () => scene.Frame, n => Seek(Math.Min(scene.End, (int)n)), timeline.Follow, .2, 0, 100000, true, Stop);
        DragNumber(endLabel, () => scene.End, n =>
        {
            int last = scene.Models.SelectMany(m => m.Parts).Select(p => p.Keys.Count == 0 ? 0 : p.Keys.Keys[^1]).DefaultIfEmpty().Max();
            scene.End = Math.Max(last, (int)n); end.Text = scene.End.ToString();
            timeline.Resize(); if (scene.Frame > scene.End) Seek(scene.End);
        }, timeline.Follow, .2, 0, 100000, true, Record);
        ToolTip.SetTip(frameLabel, "Drag to scrub frames");
        ToolTip.SetTip(endLabel, "Drag to set the last frame");
        Transport.Children.AddRange([Step("|◀", "First frame", -2), Step("◀", "Previous frame", -1), play, Step("▶", "Next frame", 1), Step("▶|", "Last frame", 2), Divider(), frameLabel, frame, endLabel, end, Divider(), Btn("+ Layer", () => Layer(part)), Btn("◆ Key pose   I", KeyPose), Btn("Remove key", () => { Record(); part.Keys.Remove(scene.Frame); Seek(scene.Frame); Refresh(); }), Btn("Frame all   F", Fit), Divider(), range]);
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
            {
                window.AddHandler(PointerPressedEvent, (_, e) =>
                {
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
        if (!frame.IsFocused) frame.Text = scene.Frame.ToString();
        timeline.InvalidateVisual();
    }
    internal void UpdateRange()
    {
        range.Text = interval.Count == 0 ? "" : interval.Max() - interval.Min() + 1 == interval.Count ? $"Range  {interval.Min()}–{interval.Max()}  ({interval.Count})" : $"{interval.Count} frames selected";
    }
    internal void Refresh() => RefreshPanels(true);
    void RefreshPanels(bool changed)
    {
        if (changed) { ClearTrails(); foreach (var c in cameras) c.ResetGhosts(); }
        end.Text = scene.End.ToString();
        Inspect(); Hierarchy(selectionOnly: !changed); timeline.Resize(); Draw(); UpdateTitle();
    }
    internal void Activate(Model m, Part p, Element? e = null, bool add = false)
    {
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
    void KeyPose() { Record(); part.Key(scene.Frame); Refresh(); }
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
        play.Content = "▶ Play"; Draw();
    }
    void Play()
    {
        if (Playing) { Stop(); Inspect(); return; }
        firstFrame = scene.Frame;
        play.Content = "Ⅱ Pause";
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
        int next = (int)((firstFrame + tick) % (scene.End + 1L));
        if (next != scene.Frame) Seek(next);
        double remaining = (tick + 1) * 1000d / scene.Fps - playback.Elapsed.TotalMilliseconds;
        if (Playing) Schedule(remaining);
    }
    void Shortcut(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;
        string? action = e.KeyModifiers.HasFlag(KeyModifiers.Control) ? e.Key switch
        {
            Key.S => e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "Save as…" : "Save",
            Key.O => "Open…",
            Key.N => "New Scene",
            Key.Z => "Undo",
            Key.Y => "Redo",
            Key.X => "Cut",
            Key.C => "Copy",
            Key.V => "Paste",
            Key.D => "Duplicate",
            Key.A => "Select All",
            _ => null
        } :
            e.Key switch { Key.Escape or Key.Enter or Key.Q => "Select", Key.W => "Move", Key.E => "Rotate", Key.R => "Scale", Key.Delete => "Delete", Key.F => "Fit", Key.I => "Key", Key.Space => "Play", Key.Left => "Prev", Key.Right => "Next", _ => null };
        if (action != null) { e.Handled = true; Run(action); }
    }
}
