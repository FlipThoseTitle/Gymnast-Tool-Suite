using Avalonia.Media.TextFormatting;
using Avalonia.Media.Imaging;
namespace Gymnast_Tool_Suite.Views;

internal class Surface : Control
{
    protected static void Label(DrawingContext c, string text, double x, double y, IBrush? color = null)
    {
        c.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface.Default, 11, color ?? Brush.Parse("#202020")), new(x, y));
    }
    protected static void Poly(DrawingContext c, IBrush brush, params Point[] points)
    {
        var path = new StreamGeometry();
        using (var g = path.Open()) { g.BeginFigure(points[0], true); foreach (var p in points.Skip(1)) g.LineTo(p); g.EndFigure(true); }
        c.DrawGeometry(brush, null, path);
    }
}
internal sealed partial class Timeline(MainView ui) : Surface
{
    const int LabelWidth = 178, FrameStart = LabelWidth + 12, RulerHeight = 28, EndSpace = 94, RowHeight = 28, MinCell = 7;
    static readonly IBrush BeyondEnd = Brush.Parse("#D4D4D4");
    static readonly IBrush EndLine = Brush.Parse("#B91C1C");
    static readonly IBrush EndFlag = Brush.Parse("#D52222");
    static readonly IBrush Paper = Brush.Parse("#F0F0F0");
    static readonly IBrush Lavender = Brush.Parse("#C6C6E5");
    static readonly IBrush FixedMint = Brush.Parse("#75DCB9");
    static IBrush CurveBrush(Interpolation curve) => curve switch
    {
        Interpolation.Fixed => FixedMint,
        Interpolation.Linear => Brushes.Wheat,
        Interpolation.Bezier => Brushes.LightBlue,
        _ => Brushes.White
    };
    static readonly IBrush KeyBlue = Brush.Parse("#6567FF");
    static readonly IBrush OtherKey = Brush.Parse("#9B9CE3");
    static readonly IBrush Selection = Brush.Parse("#FFD747");
    static readonly IBrush GridInk = Brush.Parse("#191919");
    static readonly Typeface Face = new("Segoe UI");

    (Model Model, Part Source)[] layers = [];
    readonly Dictionary<(string text, bool white), TextLayout> labels = [];
    readonly Queue<(string text, bool white)> labelOrder = [];
    enum ActionMode { None, Scrub, Select, Move, Stretch }
    ActionMode mode;
    int anchor = -1, tip = -1;
    int? rangeStart;
    bool extend, remove;
    HashSet<int> original = [];
    string? hover;
    Part? selectionLayer;
    int delta;
    bool blocked, copying;
    double WidthInView => ui.Scroll.Viewport.Width > 0 ? ui.Scroll.Viewport.Width : ui.Scroll.Bounds.Width;
    double? zoomCell;
    double Cell => zoomCell ?? Math.Clamp((WidthInView - FrameStart - EndSpace) / (ui.scene.End + 1), MinCell, 16);
    double Offset => ui.Scroll.Offset.X;
    double Top => ui.Scroll.Offset.Y;
    double Boundary(int frame) => FrameStart + Math.Round(frame * Cell);
    double Center(int frame) => Math.Floor((Boundary(frame) + Boundary(frame + 1)) / 2);
    int Frame(Point p)
    {
        int frame = Math.Clamp((int)((p.X - FrameStart) / Cell), 0, ui.scene.End);
        if (frame < ui.scene.End && p.X >= Boundary(frame + 1)) return frame + 1;
        if (frame > 0 && p.X < Boundary(frame)) return frame - 1;
        return frame;
    }
    int Row(Point p) => (int)Math.Floor((p.Y - RulerHeight) / RowHeight);

    public void Resize()
    {
        if (selectionLayer != ui.part)
        {
            ui.interval.Clear();
            rangeStart = null;
            mode = ActionMode.None;
            original.Clear();
        }
        selectionLayer = ui.part;
        if (ui.interval.RemoveWhere(i => i > ui.scene.End) > 0) ui.UpdateRange();
        ReleaseGrid();
        layers = ui.scene.Models.SelectMany(m => m.Parts.Where(p => p.Layer).Select(p => (m, p))).ToArray();
        MinWidth = FrameStart + (zoomCell ?? MinCell) * (ui.scene.End + 1) + EndSpace;
        MinHeight = RulerHeight + RowHeight * layers.Length + 1;
        ui.RequestFrame(this);
    }

    internal void Wheel(object? sender, PointerWheelEventArgs e)
    {
        e.Handled = true;
        double delta = Math.Abs(e.Delta.Y) >= Math.Abs(e.Delta.X) ? e.Delta.Y : e.Delta.X;
        if (delta == 0) return;
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            ui.Scroll.Offset = new Vector(Offset - delta * 60, Top);
            return;
        }

        double oldCell = Cell;
        double next = Math.Clamp(oldCell * Math.Pow(1.2, delta), 3, 64);
        if (next == oldCell) return;
        double x = Math.Max(0, e.GetPosition(ui.Scroll).X - FrameStart);
        double frame = (Offset + x) / oldCell;
        zoomCell = next;
        MinWidth = FrameStart + next * (ui.scene.End + 1) + EndSpace;
        ReleaseGrid();
        // Update the scroll extent before anchoring the frame beneath the pointer.
        ui.Scroll.UpdateLayout();
        ui.Scroll.Offset = new Vector(frame * next - x, Top);
        ui.RequestFrame(this);
    }

    public void Follow()
    {
        double x = Boundary(ui.scene.Frame) - Offset;
        if (WidthInView <= LabelWidth) return;
        if (x < LabelWidth || x + Cell + (ui.scene.Frame == ui.scene.End ? EndSpace : 1) > WidthInView)
            ui.Scroll.Offset = new Vector(Math.Max(0, ui.scene.Frame * Cell - (WidthInView - LabelWidth) * .32), Top);
    }

    TextLayout Text(string value, bool white = false)
    {
        var key = (value, white);
        if (labels.TryGetValue(key, out var text)) return text;
        text = new TextLayout(value, Face, 12, white ? Brushes.White : Brushes.Black);
        labelOrder.Enqueue(key);
        return labels[key] = text;
    }

    // Retire only the oldest labels between draws. A long clip should not
    // force all ruler labels to be formatted again in one frame.
    void TrimLabels(int limit)
    {
        while (labelOrder.Count > limit)
            if (labels.Remove(labelOrder.Dequeue(), out var layout)) layout.Dispose();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TrimLabels(0);
        ReleaseGrid();
        base.OnDetachedFromVisualTree(e);
    }

    // Only draw visible rows and columns. Integer boundaries keep neighboring cells
    // on a single shared, high-contrast grid line at standard desktop scaling.
    public override void Render(DrawingContext c)
    {
        TrimLabels(512);
        double w = WidthInView, h = ui.Scroll.Viewport.Height;
        if (w <= LabelWidth) return;
        if (h <= 0) h = ui.Scroll.Bounds.Height;
        double left = Offset + LabelWidth, right = Offset + w;
        double y0 = Top + RulerHeight, bottom = Top + h;
        int first = Math.Max(0, (int)Math.Floor(Math.Max(0, Offset + LabelWidth - FrameStart) / Cell));
        int last = Math.Min(ui.scene.End, (int)Math.Ceiling((right - FrameStart) / Cell));
        double cursor = Center(ui.scene.Frame);
        void Block(IBrush brush, double x, double y, double width, double height)
        {
            if (width > 0 && height > 0) c.DrawRectangle(brush, null, new Rect(x, y, width, height));
        }
        if (ui.Playing)
        {
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var key = (Offset, Top, w, h, scale);
            if (grid == null || gridView != key)
            {
                ReleaseGrid();
                gridView = key;
                grid = new(new PixelSize((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale)), new(96 * scale, 96 * scale));
                using var image = grid.CreateDrawingContext(true);
                using var origin = image.PushTransform(Matrix.CreateTranslation(-Offset, -Top));
                DrawGrid(image, w, h, left, right, y0, bottom, first, last);
            }
            c.DrawImage(grid, new Rect(Offset, Top, w, h));
        }
        else DrawGrid(c, w, h, left, right, y0, bottom, first, last);
        using (c.PushClip(new Rect(left, Top, w - LabelWidth, h)))
        {
            double limit = Boundary(ui.scene.End + 1);
            if (limit < right)
            {
                Block(BeyondEnd, limit, Top, right - limit, h);
                Block(EndLine, limit, Top, 2, h);
                var flag = Text("End " + ui.scene.End, white: true);
                double flagX = limit + 2;
                Block(EndFlag, flagX, Top + 2, flag.Width + 10, 23);
                flag.Draw(c, new(flagX + 5, Top + 5));
            }
            // Ruler numbers use the same centers as the cells below. Keep the
            // playhead readable even at the first or final frame of a long clip.
            bool visible = cursor >= left && cursor < right;
            var number = Text(ui.scene.Frame.ToString(CultureInfo.InvariantCulture), white: true);
            double tagWidth = Math.Ceiling(number.Width) + 10;
            double tagX = Math.Clamp(cursor - tagWidth / 2, left + 1, Math.Max(left + 1, Math.Min(right, limit) - tagWidth));
            for (int i = first; i <= last; i++)
            {
                double x = Center(i);
                if (i % 5 == 0) Block(GridInk, x, y0 - (i % 10 == 0 ? 5 : 3), 1, i % 10 == 0 ? 5 : 3);
                if (i % (Cell < 5 ? 20 : 10) != 0) continue;
                var tick = Text(i.ToString(CultureInfo.InvariantCulture));
                double tx = Math.Floor(x - tick.Width / 2);
                if (i == 0) tx = Math.Max(tx, LabelWidth + 1);
                if (i == ui.scene.End) tx = Math.Min(tx, Boundary(i + 1) - tick.Width - 1);
                if (visible && tx < tagX + tagWidth + 2 && tx + tick.Width > tagX - 2) continue;
                tick.Draw(c, new(tx, Top + 4));
            }
            if (visible)
            {
                Block(Brushes.Black, cursor - 1, Top, 2, h);
                Block(Brushes.Black, tagX, Top, tagWidth, 21);
                number.Draw(c, new(tagX + 5, Top + 2));
                Poly(c, Brushes.Black, new(cursor - 4, Top + 21), new(cursor + 4, Top + 21), new(cursor, y0));
            }
        }
    }
    RenderTargetBitmap? grid;
    (double offset, double top, double width, double height, double dpi) gridView;
    internal void ReleaseGrid() { grid?.Dispose(); grid = null; }
    void DrawGrid(DrawingContext c, double w, double h, double left, double right, double y0, double bottom, int first, int last)
    {
        int firstRow = Math.Max(0, (int)(Top / RowHeight));
        int lastRow = Math.Min(layers.Length - 1, (int)((bottom - RulerHeight) / RowHeight));
        double start = Boundary(first), finish = Boundary(last + 1);
        void Block(IBrush brush, double x, double y, double width, double height)
        {
            if (width > 0 && height > 0) c.DrawRectangle(brush, null, new Rect(x, y, width, height));
        }
        Block(Paper, Offset, Top, w, h);
        using (c.PushClip(new Rect(Offset, y0, w, Math.Max(0, h - RulerHeight))))
        {
            for (int row = firstRow; row <= lastRow; row++)
            {
                int y = RulerHeight + row * RowHeight;
                var (model, source) = layers[row];
                bool active = source == ui.part;
                Block(active ? Lavender : Paper, Offset, y, LabelWidth, RowHeight);
                if (active) Block(Brushes.Black, Offset, y, 3, RowHeight);
                var title = Text(model.Name + "  /  " + source.Name);
                using (c.PushClip(new Rect(Offset + 7, y, LabelWidth - 12, RowHeight)))
                    title.Draw(c, new(Offset + 8, y + Math.Floor((RowHeight - title.Height) / 2)));
                Block(GridInk, Offset, y, LabelWidth, 1);
                Block(GridInk, Offset, y + RowHeight, LabelWidth, 1);
            }
            using (c.PushClip(new Rect(left, y0, w - LabelWidth, Math.Max(0, h - RulerHeight))))
            {
                if (layers.Length == 0)
                    Text("Drag from Hierarchy or click +").Draw(c, new(left + 10, y0 + 8));
                for (int row = firstRow; row <= lastRow; row++)
                {
                    int y = RulerHeight + row * RowHeight;
                    var source = layers[row].Source;
                    bool active = source == ui.part;
                    Block(Brushes.White, start, y, finish - start, RowHeight);
                    int from = Math.Max(0, source.LeftIndex(first));
                    for (int k = from; k+1 < source.Keys.Count && source.Keys.Keys[k] <= last; k++)
                    {
                        var curve = source.Keys.Values[k].Curve;
                        if (curve == Interpolation.Step) continue;
                        double x = Boundary(source.Keys.Keys[k] + 1);
                        Block(CurveBrush(curve), x, y,
                            Boundary(source.Keys.Keys[k+1]) - x, RowHeight);
                    }
                    int run = -1;
                    for (int i = first; i <= last + 1; i++)
                    {
                        if (i <= last && source.Samples.TryGetValue(i,out var sample))
                            Block(CurveBrush(sample.Curve), Boundary(i), y, Cell, RowHeight);
                        if (i <= last && source.Keys.ContainsKey(i))
                        {
                            if (run < 0) run = i;
                        }
                        else if (run >= 0)
                        {
                            Block(active ? KeyBlue : OtherKey, Boundary(run), y, Boundary(i) - Boundary(run), RowHeight);
                            run = -1;
                        }
                    }
                    for (int i = first; i <= last; i++)
                        if (source.Ragdoll.Contains(i)) Block(Brushes.DarkOrange, Boundary(i), y+RowHeight-5, Cell, 4);
                    if (active)
                        for (int i = first; i <= last; i++)
                            if (ui.SupportColor(i) is { } color) Block(color,Boundary(i),y+4,Cell,3);
                    Block(GridInk, start, y, finish - start, 1);
                    Block(GridInk, start, y + RowHeight, finish - start, 1);
                }
                if (lastRow >= firstRow)
                    for (int i = first; i <= last + 1; i++)
                        Block(GridInk, Boundary(i), RulerHeight + firstRow * RowHeight, 1, (lastRow - firstRow + 1) * RowHeight);
                // Draw above the grid, with end caps only at actual selection boundaries.
                if (ui.interval.Count > 0 && selectionLayer != null)
                {
                    int row = Array.FindIndex(layers, layer => layer.Source == selectionLayer);
                    if (row >= firstRow && row <= lastRow)
                    {
                        bool Selected(int frame) => mode == ActionMode.Move ? original.Contains(frame - delta) : ui.interval.Contains(frame);
                        var mark = mode != ActionMode.Move ? Selection : blocked ? Brushes.Red : copying ? Brushes.DeepSkyBlue : Brushes.LimeGreen;
                        double y = RulerHeight + row * RowHeight;
                        const double thickness = 3;
                        if (ui.Stretching) DrawStretch(c,y);
                        else for (int i = first; i <= last; i++)
                        {
                            if (!Selected(i)) continue;
                            double x = Boundary(i);
                            bool capLeft = !Selected(i - 1);
                            while (i < last && Selected(i + 1)) i++;
                            double end = Boundary(i + 1);
                            double side = Math.Min(thickness, Math.Floor((end - x) / 3));
                            Block(mark, x, y, end - x, thickness);
                            Block(mark, x, y + RowHeight - thickness, end - x, thickness);
                            if (capLeft) Block(mark, x, y, side, RowHeight);
                            if (!Selected(i + 1)) Block(mark, end - side, y, side, RowHeight);
                        }
                    }
                }
            }
        }
        Block(Brushes.White, Offset, Top, w, RulerHeight);
        Text("Model").Draw(c, new(Offset + 8, Top + 5));
        Block(GridInk, Offset, y0 - 1, w, 1);
        Block(GridInk, left, Top, 1, h);
    }
    internal bool EditingKeys { get; set; }
    (int Offset, Pose Pose)[] clipboard = [];

    static Pose ClonePose(Pose pose) => new() { Curve = pose.Curve, CurveGuard = pose.CurveGuard, RecoveredCurve = pose.RecoveredCurve, Rotation = pose.Rotation, Flag = pose.Flag, Points = new(pose.Points) };

    internal bool EditKeys(string command)
    {
        if (mode != ActionMode.None) return false;
        var keys = ui.part.Keys;
        if (command == "Paste")
        {
            if (clipboard.Length == 0) return false;
            var names = ui.part.Tracks.Select(n => n.Name).ToHashSet();
            if (clipboard.Any(key => !names.IsSupersetOf(key.Pose.Points.Keys))) return false;
            return PlaceKeys(clipboard, ui.scene.Frame, false);
        }
        var frames = ui.interval.Where(keys.ContainsKey).Order().ToArray();
        if (frames.Length == 0) return false;
        if (command != "Delete")
        {
            var copies = frames.Select(i => (Offset: i - frames[0], Pose: ClonePose(keys[i]))).ToArray();
            if (command == "Duplicate") return PlaceKeys(copies, frames[^1] + 1, true);
            clipboard = copies;
            if (copies.Length == 1) ui.CopyKeyPose(copies[0].Item2);
        }
        if (command is "Cut" or "Delete") ui.DeleteKeys(frames);
        return true;
    }

    internal bool PlaceKeys((int Offset, Pose Pose)[] copies, int start, bool insert)
    {
        var keys = ui.part.Keys;
        int span = copies[^1].Offset + 1;
        int last = start + span - 1;
        // Make space on dense imported clips without overwriting the next pose.
        bool shift = insert && copies.Any(key => ui.part.Stored(start + key.Offset) != null);
        if (shift) last = Math.Max(last, ui.part.LastFrame + span);
        if (last > 100000) return false;
        ui.Record();
        if (shift)
        {
            var shifted = new SortedList<int, Pose>(keys.Count + copies.Length);
            foreach (var (frame, pose) in keys) shifted.Add(frame < start ? frame : frame + span, pose);
            ui.part.Fulcrums = ui.part.Fulcrums.ToDictionary(p => p.Key < start ? p.Key : p.Key + span,p => p.Value);
            ui.part.Ragdoll = ui.part.Ragdoll.Select(f => f < start ? f : f + span).ToHashSet();
            ui.part.Keys = keys = shifted;
            ui.part.ShiftSamples(start,span);
        }
        ui.interval.Clear();
        foreach (var (offset, pose) in copies)
        {
            ui.part.PutKey(start + offset,ClonePose(pose));
            ui.interval.Add(start + offset);
        }
        ui.part.Layer = true;
        ui.scene.End = Math.Max(ui.scene.End, last);
        rangeStart = start;
        ui.Seek(start);
        ui.Refresh();
        Follow();
        return true;
    }

    internal ContextMenu BuildMenu(bool label)
    {
        ContextMenu menu = new();
        void Add(string title, Action action)
        {
            var item = new MenuItem { Header = title };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        if (label)
        {
            if (ui.part.Keys.Count > 0)
                Add("Select All Keys", () => { ui.interval.Clear(); ui.interval.UnionWith(ui.part.Keys.Keys); ui.Draw(); });
            if (ui.part.LastFrame >= 0)
                Add("Delete All Keys", () => ui.DeleteKeys(ui.part.Keys.Keys, clearSamples:true));
            Add("Remove Layer from Timeline", () =>
            {
                ui.Record();
                ui.part.Layer = false;
                ui.interval.Clear();
                ui.Refresh();
            });
        }
        else
        {
            var source = ui.part;
            var spans = ui.InterpolationSpans();
            if (spans.Length > 0)
            {
                var options = new MenuItem { Header = "Interpolation" };
                foreach (var curve in Enum.GetValues<Interpolation>())
                {
                    var choice = new MenuItem { Header = (spans.All(i => source.MatchesCurve(i,curve)) ? "✓  " : "    ") +
                        curve.Label() };
                    choice.Click += (_, _) => ui.SetInterpolation(curve);
                    options.Items.Add(choice);
                }
                menu.Items.Add(options);
            }
            if (ui.CanSetSupport)
            {
                Add("Set Fulcrum Point", () => ui.EditSupport(true));
                Add("Clear Fulcrum Point", () => ui.EditSupport(false));
                Add("Reset to Automatic", () => ui.EditSupport(null));
            }
            if (ui.CanSetRagdoll)
            {
                Add("Set Ragdoll Interval", () => ui.SetRagdoll(true));
                Add("Clear Ragdoll Interval", () => ui.SetRagdoll(false));
            }
            var bake = new MenuItem
            {
                Header = MainView.BakeRagdollCommand,
                IsEnabled = ui.CanBakeRagdoll
            };
            Hints.Set(bake,"Bake Ragdoll to Keyframes",ui.Mode != MainView.PhysicsMode.Precomputed
                ? "Turn on Calculated Physics, then select the frames you want to keep."
                : ui.part.Primitive != null
                    ? ui.CanBakeRagdoll ? "Save this shape’s position and rotation on the selected frames. Existing keys there will be replaced."
                        : "Turn off Fixed and select frames on this shape’s timeline row."
                    : ui.CanBakeRagdoll ? "Replace the selected ragdoll frames and their keys with calculated poses. Moving shapes on the timeline also get keys."
                        : "Select frames marked for ragdoll motion on this layer.");
            ToolTip.SetShowOnDisabled(bake, true);
            bake.Click += (_, _) => ui.Run(MainView.BakeRagdollCommand);
            menu.Items.Add(bake);
            menu.Items.Add(new Separator());
            if (!ui.interval.All(ui.part.Keys.ContainsKey)) Add("Set Keyframe", () => ui.Run("Key"));
            if (ui.interval.Any(ui.part.Keys.ContainsKey))
            {
                Add("Copy Keys", () => EditKeys("Copy"));
                Add("Cut Keys", () => EditKeys("Cut"));
                Add("Duplicate Keys", () => EditKeys("Duplicate"));
                Add("Delete Selected Keys", () => EditKeys("Delete"));
            }
            int poseFrame = tip;
            void AtFrame(string action)
            {
                if (poseFrame != ui.scene.Frame) ui.Seek(poseFrame);
                ui.PoseCommand(action);
            }
            Add("Mirror Pose", () => AtFrame("Mirror Pose"));
            Add("Copy Pose", () => AtFrame("Copy Pose"));
            if (ui.HasPoseCopy)
            {
                Add("Paste Pose", () => AtFrame("Paste Pose"));
                Add("Paste Mirrored Pose", () => AtFrame("Paste Mirrored Pose"));
            }
            if (clipboard.Length > 0) Add("Paste Keys at Playhead", () => EditKeys("Paste"));
            Add("Clear Selection", () => { ui.interval.Clear(); ui.Draw(); });
        }
        return menu;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (mode != ActionMode.None) return;
        EditingKeys = true;
        var buttons = e.GetCurrentPoint(this).Properties;
        var p = e.GetPosition(this);
        bool ruler = p.Y < Top + RulerHeight;
        bool label = p.X < LabelWidth + Offset;
        int row = Row(p);
        if (ruler && (label || !buttons.IsLeftButtonPressed)) return;
        if ((!ruler && (row < 0 || row >= layers.Length)) || p.X >= Boundary(ui.scene.End + 1))
        {
            if (buttons.IsLeftButtonPressed) { ui.interval.Clear(); ui.Draw(); }
            return;
        }
        if (!ruler && !label && buttons.IsLeftButtonPressed && BeginStretch(e,row,p)) return;
        // The second press must not toggle a key or undo the first Ctrl click.
        if (!ruler && !label && buttons.IsLeftButtonPressed && !e.KeyModifiers.HasFlag(KeyModifiers.Alt) && e.ClickCount == 2 &&
            ui.part == layers[row].Source && Frame(p) == tip)
        {
            e.Handled = true;
            return;
        }
        ui.Stop();
        if (!ruler && ui.part != layers[row].Source) ui.Activate(layers[row].Model, layers[row].Source);
        e.Handled = true;
        tip = anchor = Frame(p);
        if (buttons.IsRightButtonPressed)
        {
            if (!ui.PreviewingTween || tip != ui.scene.Frame)
            {
                if (!label && !ui.interval.Contains(tip)) { ui.interval.Clear(); ui.interval.Add(tip); }
                ui.Draw();
            }
            BuildMenu(label).Open(this);
            return;
        }
        if (label) { ui.interval.Clear(); ui.Draw(); return; }
        copying = !ruler && e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        if (buttons.IsMiddleButtonPressed || copying && buttons.IsLeftButtonPressed)
        {
            if (!copying && !ui.part.Keys.ContainsKey(anchor)) return;
            if (!ui.interval.Contains(anchor))
            {
                if (ui.part.Stored(anchor) == null && !ui.part.Ragdoll.Contains(anchor)) return;
                ui.interval.Clear();
                ui.interval.Add(anchor);
            }
            original.Clear();
            original.UnionWith(copying ? ui.interval : ui.interval.Where(ui.part.Keys.ContainsKey));
            mode = ActionMode.Move;
            delta = 0;
            blocked = false;
        }
        else if (buttons.IsLeftButtonPressed)
        {
            mode = ruler ? ActionMode.Scrub : ActionMode.Select;
            if (ruler) ui.Seek(tip);
            else
            {
                bool range = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
                extend = e.KeyModifiers.HasFlag(KeyModifiers.Control);
                if (range) anchor = Math.Clamp(rangeStart ?? ui.scene.Frame, 0, ui.scene.End);
                else rangeStart = anchor;
                original.Clear();
                if (extend) original.UnionWith(ui.interval);
                remove = extend && !range && original.Contains(anchor);
                SelectSpan();
                if (!extend && !range) ui.Seek(tip);
            }
        }
        else return;
        e.Pointer.Capture(this);
        ui.Draw();
    }

    void PreviewMove(int frame)
    {
        delta = Math.Clamp(frame - anchor, -original.Min(), ui.scene.End - original.Max());
        blocked = copying
            ? original.Any(i => original.Contains(i+delta) || ui.part.Stored(i+delta) != null || ui.part.Ragdoll.Contains(i+delta) || ui.part.Fulcrums.ContainsKey(i+delta))
            : original.Any(i => ui.part.Keys.ContainsKey(i + delta) && !original.Contains(i + delta));
        ui.RequestFrame(this);
    }

    void CommitMove()
    {
        if (blocked || delta == 0) return;
        if (copying)
        {
            DuplicateInterval();
            return;
        }
        if (!original.All(ui.part.Keys.ContainsKey)) return;
        var keys = ui.part.Keys;
        var moving = original.Select(i => (Frame: i, Pose: keys[i])).ToArray();
        ui.Record();
        var held = moving.Where(k=>ui.part.Fulcrums.ContainsKey(k.Frame))
            .ToDictionary(k=>k.Frame,k=>ui.part.Fulcrums[k.Frame]);
        foreach (var f in held.Keys) ui.part.Fulcrums.Remove(f);
        foreach (var (f,marks) in held)
        {
            if (!ui.part.Fulcrums.TryGetValue(f+delta,out var dest)) ui.part.Fulcrums[f+delta]=dest=[];
            foreach (var (name,hold) in marks) dest[name]=hold;
        }
        foreach (var key in moving) { ui.part.ReleaseCurveGuards(key.Frame); keys.Remove(key.Frame); }
        ui.interval.Clear();
        foreach (var key in moving)
        {
            ui.part.PutKey(key.Frame + delta,key.Pose);
            ui.interval.Add(key.Frame + delta);
        }
        rangeStart = anchor + delta;
        ui.Seek(anchor + delta);
        ui.Refresh();
    }

    void DuplicateInterval()
    {
        var source = ui.part;
        // Snapshot before inserting keys: inserting even one changes interpolation.
        List<(int Frame, Pose Pose, bool Sample)> poses = [];
        foreach (int frame in original.Order())
        {
            if (source.Stored(frame) is { } stored)
                poses.Add((frame+delta,ClonePose(stored),source.Samples.ContainsKey(frame)));
            else if ((!original.Contains(frame-1) || !original.Contains(frame+1)) &&
                source.Keys.Count > 0 && frame > source.Keys.Keys[0] && frame < source.Keys.Keys[^1])
            {
                // A selection may start or end between two authored keys.
                var pose = new Pose { Flag = 1, Curve = source.CurveAt(frame), Rotation = source.Primitive == null ? null : source.RotationAt(frame) };
                source.Sample(frame,pose.Points);
                poses.Add((frame+delta,pose,false));
            }
        }
        var ragdoll = original.Where(source.Ragdoll.Contains).Select(f => f+delta).ToArray();
        if (poses.Count == 0 && ragdoll.Length == 0) return;
        ui.Record();
        // Insert keys first so they cannot expire guards in the copied span.
        foreach (var (frame,pose,sample) in poses)
            if (!sample) source.PutKey(frame,pose);
        foreach (var (frame,pose,sample) in poses)
            if (sample) source.Samples.Add(frame,pose);
        source.Ragdoll.UnionWith(ragdoll);
        foreach (int f in original) if (source.Fulcrums.TryGetValue(f,out var pins)) source.Fulcrums[f+delta] = new(pins);
        ui.interval.Clear();
        foreach (int frame in original) ui.interval.Add(frame+delta);
        rangeStart = anchor+delta;
        ui.Seek(anchor+delta);
        ui.Refresh();
    }

    void SelectSpan()
    {
        var selected = ui.interval;
        selected.Clear();
        if (extend) selected.UnionWith(original);
        int end = Math.Max(anchor, tip);
        for (int i = Math.Min(anchor, tip); i <= end; i++)
            if (remove) selected.Remove(i);
            else selected.Add(i);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        if (mode == ActionMode.None)
        {
            int i = Row(p);
            string? hint = p.Y < Top + RulerHeight ? "Preview a Frame"
                : i >= 0 && i < layers.Length ? $"{layers[i].Source.Name} in {layers[i].Model.Name}" : null;
            if (hint != hover)
            {
                hover = hint;
                if (hint == null) ToolTip.SetTip(this,null);
                else Hints.Set(this,hint,p.Y < Top + RulerHeight
                    ? "Drag along the ruler to preview motion without changing your selection."
                    : "Drag or Shift-click to select a range. Ctrl-click to add or remove a frame.\nMiddle-drag a key to move it. Alt-drag a selection to duplicate it. Red means the destination is occupied. Right-click for motion and physics options.");
            }
            return;
        }
        if (mode == ActionMode.Stretch) { PreviewStretch(p); e.Handled = true; return; }
        int n = Frame(p);
        if (mode == ActionMode.Move && !copying && e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            copying = true;
            original.UnionWith(ui.interval);
        }
        else if (n == tip) return;
        tip = n;
        if (mode == ActionMode.Scrub) ui.Scrub(tip);
        else if (mode == ActionMode.Move) PreviewMove(tip);
        else
        {
            SelectSpan();
            ui.Draw();
        }
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (mode == ActionMode.None) return;
        if (mode == ActionMode.Stretch)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            PreviewStretch(e.GetPosition(this));
            CommitStretch();
        }
        if (mode == ActionMode.Move)
        {
            PreviewMove(Frame(e.GetPosition(this)));
            CommitMove();
        }
        if (mode == ActionMode.Scrub) ui.FinishScrub();
        stretchPointer = null;
        mode = ActionMode.None;
        original.Clear();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (mode == ActionMode.Scrub) ui.FinishScrub();
        stretchPointer = null;
        mode = ActionMode.None;
        original.Clear();
        ui.RequestFrame(this);
        base.OnPointerCaptureLost(e);
    }
}
