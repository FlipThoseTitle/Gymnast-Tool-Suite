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
internal sealed class Timeline(MainView ui) : Surface
{
    const int LabelWidth = 178, RulerHeight = 22, RowHeight = 28, MinCell = 7;
    static readonly IBrush Paper = Brush.Parse("#F0F0F0");
    static readonly IBrush Lavender = Brush.Parse("#C6C6E5");
    static readonly IBrush KeyBlue = Brush.Parse("#6567FF");
    static readonly IBrush OtherKey = Brush.Parse("#9B9CE3");
    static readonly IBrush Selection = Brush.Parse("#FFD747");
    static readonly IBrush GridInk = Brush.Parse("#191919");
    static readonly Typeface Face = new("Segoe UI");

    (Model Model, Part Source)[] layers = [];
    readonly Dictionary<string, FormattedText> labels = [];
    enum ActionMode { None, Scrub, Select }
    ActionMode mode;
    int anchor = -1, tip = -1, previousAnchor = -1;
    bool extend, remove;
    HashSet<int> original = [];
    string? hover;
    Part? anchorLayer;
    double WidthInView => ui.Scroll.Viewport.Width > 0 ? ui.Scroll.Viewport.Width : ui.Scroll.Bounds.Width;
    double Cell => Math.Clamp((WidthInView - LabelWidth - 1) / (ui.scene.End + 1), MinCell, 16);
    double Offset => ui.Scroll.Offset.X;
    double Top => ui.Scroll.Offset.Y;
    double Boundary(int frame) => LabelWidth + Math.Round(frame * Cell);
    double Center(int frame) => Math.Floor((Boundary(frame) + Boundary(frame + 1)) / 2);
    int Frame(Point p)
    {
        int frame = Math.Clamp((int)((p.X - LabelWidth) / Cell), 0, ui.scene.End);
        if (frame < ui.scene.End && p.X >= Boundary(frame + 1)) return frame + 1;
        if (frame > 0 && p.X < Boundary(frame)) return frame - 1;
        return frame;
    }
    int Row(Point p) => (int)Math.Floor((p.Y - RulerHeight) / RowHeight);

    public void Resize()
    {
        layers = ui.scene.Models.SelectMany(m => m.Parts.Where(p => p.Layer).Select(p => (m, p))).ToArray();
        MinWidth = LabelWidth + MinCell * (ui.scene.End + 1) + 1;
        MinHeight = RulerHeight + RowHeight * layers.Length + 1;
        InvalidateVisual();
    }

    public void Follow()
    {
        double x = Boundary(ui.scene.Frame) - Offset;
        if (WidthInView <= LabelWidth) return;
        if (x < LabelWidth || x + Cell > WidthInView - 1)
            ui.Scroll.Offset = new Vector(Math.Max(0, ui.scene.Frame * Cell - (WidthInView - LabelWidth) * .32), Top);
    }

    FormattedText Text(string value)
    {
        if (labels.TryGetValue(value, out var text)) return text;
        if (labels.Count >= 512) labels.Clear();
        return labels[value] = new FormattedText(value, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                                                Face, 12, Brushes.Black);
    }

    // Only draw visible rows and columns. Integer boundaries keep neighboring cells
    // on a single shared, high-contrast grid line at standard desktop scaling.
    public override void Render(DrawingContext c)
    {
        double w = WidthInView, h = ui.Scroll.Viewport.Height;
        if (w <= LabelWidth) return;
        if (h <= 0) h = ui.Scroll.Bounds.Height;
        double left = Offset + LabelWidth, right = Offset + w;
        double y0 = Top + RulerHeight, bottom = Top + h;
        int first = Math.Max(0, (int)Math.Floor(Offset / Cell));
        int last = Math.Min(ui.scene.End, (int)Math.Ceiling((right - LabelWidth) / Cell));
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
            // Ruler numbers use the same centers as the cells below. Keep the
            // playhead readable even at the first or final frame of a long clip.
            bool visible = cursor >= left && cursor < right;
            var number = Text(ui.scene.Frame.ToString(CultureInfo.InvariantCulture));
            double tagWidth = Math.Ceiling(number.Width) + 10;
            double tagX = Math.Clamp(cursor - tagWidth / 2, left + 1, Math.Max(left + 1, right - tagWidth));
            for (int i = first; i <= last; i++)
            {
                double x = Center(i);
                if (i % 5 == 0) Block(GridInk, x, y0 - (i % 10 == 0 ? 5 : 3), 1, i % 10 == 0 ? 5 : 3);
                if (i % 10 != 0) continue;
                var tick = Text(i.ToString(CultureInfo.InvariantCulture));
                double tx = Math.Floor(x - tick.Width / 2);
                if (i == 0) tx = Math.Max(tx, LabelWidth + 1);
                if (i == ui.scene.End) tx = Math.Min(tx, Boundary(i + 1) - tick.Width - 1);
                if (visible && tx < tagX + tagWidth + 2 && tx + tick.Width > tagX - 2) continue;
                c.DrawText(tick, new(tx, Top));
            }
            if (visible)
            {
                Block(Brushes.Black, cursor - 1, Top, 2, h);
                Block(Brushes.Black, tagX, Top, tagWidth, 17);
                c.DrawText(new FormattedText(ui.scene.Frame.ToString(CultureInfo.InvariantCulture),
                    CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, 12, Brushes.White), new(tagX + 5, Top));
                Poly(c, Brushes.Black, new(cursor - 4, Top + 17), new(cursor + 4, Top + 17), new(cursor, y0));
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
                    c.DrawText(title, new(Offset + 8, y + Math.Floor((RowHeight - title.Height) / 2)));
                Block(GridInk, Offset, y, LabelWidth, 1);
                Block(GridInk, Offset, y + RowHeight, LabelWidth, 1);
            }
            using (c.PushClip(new Rect(left, y0, w - LabelWidth, Math.Max(0, h - RulerHeight))))
            {
                if (layers.Length == 0)
                    c.DrawText(Text("Drag a source from Hierarchy here or click + Layer"), new(left + 10, y0 + 8));
                for (int row = firstRow; row <= lastRow; row++)
                {
                    int y = RulerHeight + row * RowHeight;
                    var source = layers[row].Source;
                    bool active = source == ui.part;
                    Block(Brushes.White, start, y, finish - start, RowHeight);
                    int run = -1;
                    for (int i = first; i <= last + 1; i++)
                    {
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
                    if (active && ui.interval.Count != 0)
                        for (int i = first; i <= last; i++)
                            if (ui.interval.Contains(i))
                                Block(Selection, Boundary(i), y, Boundary(i + 1) - Boundary(i), 7);
                    Block(GridInk, start, y, finish - start, 1);
                    Block(GridInk, start, y + RowHeight, finish - start, 1);
                }
                if (lastRow >= firstRow)
                    for (int i = first; i <= last + 1; i++)
                        Block(GridInk, Boundary(i), RulerHeight + firstRow * RowHeight, 1, (lastRow - firstRow + 1) * RowHeight);
            }
        }
        Block(Brushes.White, Offset, Top, w, RulerHeight);
        c.DrawText(Text("Model  /  Source"), new(Offset + 8, Top + 2));
        Block(GridInk, Offset, y0 - 1, w, 1);
        Block(GridInk, left, Top, 1, h);
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var p = e.GetPosition(this);
        if (mode != ActionMode.None) return;
        bool ruler = p.Y < Top + RulerHeight;
        int row = Row(p);
        if (!ruler && (row < 0 || row >= layers.Length))
        {
            ui.interval.Clear();
            previousAnchor = -1;
            ui.Draw();
            return;
        }
        if (!ruler && (ui.part != layers[row].Source || p.X < LabelWidth + Offset))
        {
            ui.Stop();
            ui.Activate(layers[row].Model, layers[row].Source);
            previousAnchor = -1;
        }
        if (p.X < LabelWidth + Offset || p.X >= Boundary(ui.scene.End + 1)) return;
        ui.Stop();
        e.Handled = true;
        e.Pointer.Capture(this);
        tip = Frame(p);
        if (ruler)
        {
            mode = ActionMode.Scrub;
            ui.Seek(tip);
            return;
        }
        mode = ActionMode.Select;
        extend = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift) && previousAnchor >= 0 && anchorLayer == ui.part;
        anchorLayer = ui.part;
        anchor = shift ? Math.Min(previousAnchor, ui.scene.End) : tip;
        previousAnchor = anchor;
        original.Clear();
        if (extend) original.UnionWith(ui.interval);
        remove = extend && original.Contains(anchor);
        if (extend || shift) SelectSpan();
        else { ui.interval.Clear(); ui.UpdateRange(); }
        if (!extend && !shift)
        {
            ui.Seek(tip);
            if (e.ClickCount == 2) ui.Run("Key");
        }
        else ui.Draw();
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
            string? hint = p.Y < Top + RulerHeight ? "Drag the ruler to scrub without changing the selection"
                : i >= 0 && i < layers.Length ? layers[i].Model.Name + " / " + layers[i].Source.Name
                    + "   ·   Drag to select a range, Ctrl-click to toggle frames" : null;
            if (hint != hover) ToolTip.SetTip(this, hover = hint);
            return;
        }
        int n = Frame(p);
        if (n == tip) return;
        tip = n;
        if (mode == ActionMode.Scrub) ui.Seek(tip);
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
        mode = ActionMode.None;
        original.Clear();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        mode = ActionMode.None;
        original.Clear();
        base.OnPointerCaptureLost(e);
    }
}
