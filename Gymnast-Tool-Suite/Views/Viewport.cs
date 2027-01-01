using System.Runtime.CompilerServices;
using static System.Math;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Media.Imaging;
namespace Gymnast_Tool_Suite.Views;

internal partial class Viewport : Surface
{
    static readonly RadialGradientBrush ballBrush = new()
    {
        GradientOrigin = new RelativePoint(.32, .27, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.FromArgb(19, 238, 238, 238), 0),
            new GradientStop(Color.FromArgb(12, 125, 125, 125), .6),
            new GradientStop(Color.FromArgb(23, 72, 72, 72), 1)
        ]
    };
    readonly MainView ui;
    float yaw, pitch, zoom = 2;
    V center = new(0, 65, 0);
    V followOffset;
    internal void ResetFollowOffset() => followOffset = default;
    bool ortho;
    Point mouse = new(-100, -100);
    public Viewport(MainView owner, int i)
    {
        settle.Tick += (_, _) => { settle.Stop(); owner.RequestFrame(this); };
        ui = owner; Focusable = true; ClipToBounds = true; Margin = new(1.5); DetachedFromVisualTree += (_, _) => { rendered = -1; models = []; ClearPose(); capsuleMesh = []; floorImage?.Dispose(); floorImage = null; ReleaseTrails(); surface.Dispose(); picker.Dispose(); turning.Stop(); settle.Stop(); gpu?.Dispose(); gpu = null; };
        ortho = i > 0; yaw = i == 0 ? .42f : i == 2 ? MathF.PI / 2 : 0; pitch = i == 0 ? .27f : i == 3 ? MathF.PI / 2 : 0;
    }
    // Vector models face +Z in their rest pose. Look toward -Z at zero yaw
    // so +X stays right and +Y stays up without reflecting the saved coordinates.
    V Right => new(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
    V Forward => new(-MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
    V Up => V.Cross(Right, Forward);
    double W => Bounds.Width;
    double H => Bounds.Height;
    Point Nav => new(30, H - 30);
    float Scale(V p) => ortho ? zoom : zoom / MathF.Max(.08f, 1 + V.Dot(p - center, Forward) * zoom / (float)Max(H * 1.45, 1));
    internal Point P(V v)
    {
        var scale = Scale(v);
        return new(W / 2 + V.Dot(v - center, Right) * scale, H / 2 - V.Dot(v - center, Up) * scale);
    }
    V World(Point p, V origin) => origin + (Right * (float)(p.X - P(origin).X) - Up * (float)(p.Y - P(origin).Y)) / Scale(origin);
    readonly Dictionary<int, DepthSurface.Run[]> ghosts = [];
    (int w, int h, V target, float zoom, float pitch, float yaw, bool orthographic) view;
    int cachedRuns;
    public void ResetGhosts() { gpu?.Invalidate(); ghosts.Clear(); cachedRuns = 0; }
    IEnumerable<int> GhostFrames(int last)
    {
        int now = ui.scene.Frame;
        if (ui.onionKeysOnly && ui.onion != 0)
        {
            var keys = ui.part.Keys;
            if (ui.onion == 3)
                return keys.Keys.Where(f => f != now && f <= last && (ui.interval.Count == 0 || ui.interval.Contains(f)));
            var (left,right) = ui.part.TweenNeighbors(now);
            List<int> neighbors = [];
            if (left >= 0 && keys.Keys[left] <= last) neighbors.Add(keys.Keys[left]);
            if (ui.onion == 2 && right < keys.Count && keys.Keys[right] <= last) neighbors.Add(keys.Keys[right]);
            return neighbors;
        }
        IEnumerable<int> frames = ui.onion switch
        {
            1 => [now - 1],
            2 => [now - 1, now + 1],
            3 => ui.interval.Count > 0 ? ui.interval : Enumerable.Range(0, last + 1),
            _ => []
        };
        return frames.Where(f => f >= 0 && f != now && f <= last);
    }
    static IEnumerable<V> GroundPoints(Model m)
    {
        var centers = m.Items.Where(e => e.Type == "CenterOfMass").ToArray();
        foreach (var node in centers.Where(e => e.F("Visible", 1) != 0)) yield return Ground(node.Position);
        if (centers.Length == 0 && WeightedCenter(m.Items, m.Positions()) is V com) yield return Ground(com);
    }
    public void RevealGround()
    {
        if (W < 40 || H < 40) return;
        var safe = new Rect(16, 16, W - 32, H - 32);
        if (ui.scene.Models.SelectMany(GroundPoints).Any(point => !safe.Contains(P(point)))) Fit();
    }
    public void Fit()
    {
        var pts = ui.scene.Models.SelectMany(m => m.Items.Where(e => e.Point).Select(e => e.Position)).ToList();
        foreach (var m in ui.scene.Models)
        {
            if (Show("Center of Mass")) pts.AddRange(GroundPoints(m));
            var last = m.Parts.Select(p => p.LastFrame).DefaultIfEmpty(-1).Max();
            foreach (var f in GhostFrames(last))
            {
                var positions = m.Positions(f);
                if (positions.Count == 0) continue;
                pts.Add(positions.Values.Aggregate(V.Min)); pts.Add(positions.Values.Aggregate(V.Max));
            }
        }
        foreach (var cube in ui.scene.Models.SelectMany(m => m.Items).Where(n => n.IsBlock))
        {
            pts.Add(cube.Position + Blocks.Size(cube)/2);
            pts.Add(cube.Position - Blocks.Size(cube)/2);
        }
        if (ui.PreviewOffset != default && ui.DisplayPreview(ui.scene.Frame) is {} preview)
            pts.AddRange(ui.part.Nodes.Select(n=>preview[n.Name]));
        FitPoints(pts);
    }
    internal void FitPoints(List<V> pts)
    {
        if (pts.Count == 0) { zoom = 2; center = new(0, 65, 0); return; }
        center = (pts.Aggregate(V.Min) + pts.Aggregate(V.Max)) / 2;
        double w = W > 1 ? W : ui.Bounds.Width - 245, h = H > 1 ? H : ui.Bounds.Height - 190;
        double scaleLimit = double.PositiveInfinity;
        foreach (var point in pts)
        {
            var d = point - center;
            double size = Max(Abs(V.Dot(d, Right)) / (w * .42), Abs(V.Dot(d, Up)) / (h * .42));
            if (!ortho) size -= V.Dot(d, Forward) / (h * 1.45);
            if (size > 0) scaleLimit = Min(scaleLimit, 1 / size);
        }
        zoom = (float)Clamp(scaleLimit, .002, Max(2, Min(w, h) / 40));
    }
    static readonly IBrush[] colors = [Brush.Parse("#DF4644"), Brush.Parse("#15A660"), Brush.Parse("#3076E7")];
    static readonly V[] axes = [V.UnitX, V.UnitY, V.UnitZ];
    static readonly IBrush gold = Brush.Parse("#FFCB00"), ink = Brush.Parse("#172132");
    readonly DepthSurface surface = new(), picker = new();
    DepthSurface depth => picking ? picker : surface;
    bool picking;
    float dpi = 1;
    readonly List<(Point start, Point end, V axis)> handles = [];
    internal bool IsMusclePreview { get; init; }
    bool Show(string n) => ui.show.Contains(n) || IsMusclePreview && n == "Muscles";
    static readonly ImmutablePen perspectiveGrid = new(0xff939393, .8), orthoGrid = new(0x85939393, .8),
        perimeter = new(0xff858585, 1.15), horizonPen = new(0xff949494, 1.25);
    static readonly ImmutableSolidColorBrush groundFill = new(0xffc8c8c8);
    static readonly IPen[] axisPens = colors.Select(color => (IPen)new Pen(color, 2)).ToArray();
    static readonly Pen navPen = new(ink, .9), fixedPen = new(Brushes.Red, 1.4);
    static readonly Vector[] directions = [new(1, 0), new(-1, 0), new(0, 1), new(0, -1)];
    void GroundLine(DrawingContext c, IPen pen, V a, V b)
    {
        // Clip the floor at the same projection limit as the viewport guides.
        if (ortho) { c.DrawLine(pen, P(a), P(b)); return; }
        float near = -.92f * (float)Max(H * 1.45, 1) / zoom;
        float da = V.Dot(a - center, Forward), db = V.Dot(b - center, Forward);
        if (da < near && db < near) return;
        if (da < near) a = V.Lerp(a, b, (near - da) / (db - da));
        else if (db < near) b = V.Lerp(b, a, (near - db) / (da - db));
        c.DrawLine(pen, P(a), P(b));
    }
    static TextLayout CaptionText(string text, IBrush color) =>
        new(text, Typeface.Default, 11, color);
    static readonly TextLayout[] axisLabels = colors.Select((color, i) => CaptionText("XYZ"[i].ToString(), color)).ToArray();
    static readonly TextLayout perspectiveLabel = CaptionText("Perspective", Brush.Parse("#202020")),
        orthoLabel = CaptionText("Orthographic", Brush.Parse("#202020"));
    RenderTargetBitmap? floorImage;
    (Size size, double scale, V center, float zoom, float yaw, float pitch, bool ortho, bool axis) floorView;

    void DrawFloor(DrawingContext c)
    {
        c.DrawRectangle(Brushes.White, null, new Rect(Bounds.Size));
        double horizon = ortho && !Aligned ? (Forward.Y < 0 ? 0 : H) : ortho ? P(default).Y : H / 2 - Tan(pitch) * H * 1.45;
        bool inverted = MathF.Cos(pitch) < -.001f;
        if (Abs(Forward.Y) > .9999f || ortho && !Aligned && Abs(Forward.Y) > .0001f)
            horizon = (Forward.Y < 0) != inverted ? 0 : H;
        horizon = Clamp(horizon, 0, H);
        c.DrawRectangle(groundFill, null, inverted ? new Rect(0, 0, W, horizon) : new Rect(0, horizon, W, H - horizon));
        if (Show("Grid"))
        {
            const int halfSize = 150, spacing = 10;
            var grid = ortho ? orthoGrid : perspectiveGrid;

            if (ortho && Aligned)
            {
                var origin = P(default); double gap = zoom * spacing; while (gap < 12) gap *= 5;
                for (double x = origin.X % gap; x < W; x += gap) c.DrawLine(grid, new(x, 0), new(x, H));
                for (double y = origin.Y % gap; y < H; y += gap) c.DrawLine(grid, new(0, y), new(W, y));
            }
            else for (int i = -halfSize; i <= halfSize; i += spacing)
            {
                var pen = Abs(i) == halfSize ? perimeter : grid;
                GroundLine(c, pen, new(i, 0, -halfSize), new(i, 0, halfSize));
                GroundLine(c, pen, new(-halfSize, 0, i), new(halfSize, 0, i));
            }
        }
        if (horizon > 0 && horizon < H)
            c.DrawLine(horizonPen, new(0, horizon), new(W, horizon));
        if (Show("Origin Axis")) for (int i = 0; i < 3; i++)
        {
            var tip = P(axes[i] * 35); c.DrawLine(axisPens[i], P(default), tip);
            axisLabels[i].Draw(c, new Point(tip.X + 3, tip.Y - 9));
        }
    }

    void DrawBackground(DrawingContext c)
    {
        double displayScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        var key = (Bounds.Size, displayScale, center, zoom, yaw, pitch, ortho, Show("Origin Axis"));
        // Rasterize only after the camera settles. A moving view draws directly
        // and never stretches an old image to fit the new projection.
        if (floorView != key || !Show("Grid"))
        {
            floorImage?.Dispose();
            floorImage = null;
            floorView = key;
            DrawFloor(c);
        }
        else
        {
            if (floorImage == null)
            {
                var size = PixelSize.FromSize(Bounds.Size, displayScale);
                floorImage = new RenderTargetBitmap(size, new(96 * displayScale, 96 * displayScale));
                using var target = floorImage.CreateDrawingContext();
                DrawFloor(target);
            }
            c.DrawImage(floorImage, new Rect(floorImage.Size));
        }
    }

    // For link-like selections the red scale handle follows End1 -> End2.
    // Keep the reference axis away from parallel, including vertical links.
    V[] GizmoAxes()
    {
        if (ui.tool is not ("Rotate" or "Scale") || ui.selected.Count != 1 || ui.selected.LastOrDefault() is not { } item ||
            item.Type is not ("Edge" or "Muscle" or "Capsule")) return axes;
        var index = ui.RenderIndex(ui.model);
        if (item.Type == "Capsule" && !index.TryGetValue(item["Edge"], out item)) return axes;
        if (!index.TryGetValue(item["End1"], out var a) || !index.TryGetValue(item["End2"], out var b)) return axes;
        var delta = b.Position - a.Position;
        if (delta.LengthSquared() < 1e-10f) return axes;
        var x = V.Normalize(delta);
        var z = V.Normalize(V.Cross(x, Abs(x.Y) < .99f ? V.UnitY : V.UnitZ));
        return [x, V.Cross(z, x), z];
    }

    public override void Render(DrawingContext c)
    {
        handles.Clear(); gizmo = null;
        if (W < 1 || H < 1) return;
        double displayScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        DrawScene(c);
        if (ui.PickingPivot) { DrawPivotNodes(c); return; }
        if (ui.MusclePreviewOpen)
        {
            if (ui.MusclePreview is { } preview)
            {
                var positions = ui.Positions(ui.model);
                void DrawConstraints(IEnumerable<Element> links, IPen pen)
                {
                    foreach (var link in links)
                        GroundLine(c,pen,positions[link["End1"]],positions[link["End2"]]);
                }
                bool Replaced(Element e) => preview.Replacements.Contains(MusclePlan.Endpoints(e));
                DrawConstraints(preview.Remove.Where(e => !Replaced(e)), new Pen(Brush.Parse("#D04A00"),3,DashStyle.Dash));
                DrawConstraints(preview.Add.Where(Replaced), new Pen(Brush.Parse("#9135B3"),4,DashStyle.DashDot));
                DrawConstraints(preview.Add.Where(e => !Replaced(e)), new Pen(Brush.Parse("#034669"),4));
                DrawConstraints(preview.Add.Where(e => !Replaced(e)), new Pen(Brush.Parse("#44EAFC"),2));
            }
            return;
        }
        foreach (var cube in ui.selected.Where(n => n.IsBlock && n.F("Visible",1) != 0))
        {
            var size = Blocks.Size(cube);
            var at = ui.Positions(ui.model)[cube.Name];
            var outline = new Pen(gold,1.7);
            var rotation = ui.BlockRotation(ui.model,cube);
            V CornerAt(int i) => at + V.Transform(Blocks.Corner(Blocks.Faces[i],size,Blocks.Rise(cube)),rotation);
            for (int i=0;i<Blocks.Faces.Length;i+=4)
            {
                V first = CornerAt(i), b = CornerAt(i+1), d = CornerAt(i+3);
                var normal = V.Cross(b-first,d-first);
                if (V.Dot(normal,ortho ? Forward : first-center + Forward*(float)(H*1.45/zoom)) >= 0) continue;
                for (int j=0;j<4;j++) GroundLine(c,outline,CornerAt(i+j),CornerAt(i+(j+1)%4));
            }
        }
        DrawAutoPhysics(c);
        if (Show("Angular Momentum")) DrawMomentum(c);
        if (boxing && ((Vector)(mouse - down)).Length > 3)
            c.DrawRectangle(Brush.Parse("#223A7ACF"), new Pen(Brush.Parse("#245798"), 1), Box);
        if (drag && recorded && moving.Count == 1 && ui.tool is "Move" or "Select")
        {
            var actual = P(moving.First().Position);
            c.DrawLine(new Pen(colors[2], 1), actual, mouse);
            c.DrawEllipse(null, new Pen(colors[2], 1), actual, 10, 10);
        }
        bool editable = ui.Mode == MainView.PhysicsMode.Off || ui.Mode == MainView.PhysicsMode.Live && ui.tool == "Move";
        bool movingGhost = PreviewGizmo;
        if (movingGhost || editable && (PrimitiveMove || ui.tool is "Move" or "Rotate" or "Scale") && ui.selected.Any(x => x.F("Visible", 1) != 0))
        {
            var set = ui.model.Vertices(ui.selected);
            if (movingGhost || set.Count>0)
            {
                var basis = GizmoAxes();
                var pivot = movingGhost ? PreviewPivot() : ui.Pivot(set);
                if (ui.Mode == MainView.PhysicsMode.Live)
                {
                    var positions = ui.Positions(ui.model);
                    pivot = set.Aggregate(V.Zero,(sum,n) => sum+positions[n.Name])/set.Count;
                }
                var p = P(pivot); gizmo = p;
                bool centerActive = drag ? axis == default : hoverCenter;
                bool ballActive = drag ? trackball : hoverBall;
                if (ui.tool == "Rotate")
                    c.DrawEllipse(ballBrush, new Pen(ballActive ? gold : Brushes.Gray, ballActive ? 1.6 : .8),
                        p, BallRadius, BallRadius);
                int axisCount = ui.tool == "Scale" && ui.selected.Count == 1 && ui.selected.First().Type is "Edge" or "Muscle" ? 1 : 3;
                for (int i = 0; i < axisCount; i++)
                {
                    bool lit = (drag || MovingPreview ? axis : hover) == basis[i];
                    var color = lit ? gold : colors[i];
                    if (ui.tool == "Rotate")
                    {
                        var u = basis[(i + 1) % 3]; var v = basis[(i + 2) % 3];
                        float radius = 76 / Scale(pivot);
                        var prev = P(pivot + u * radius);
                        var pen = new Pen(color, lit ? 2.6 : 1.65);
                        for (int j = 1; j <= 72; j++)
                        {
                            float angle = MathF.Tau * j / 72;
                            var next = P(pivot + radius * (u * MathF.Cos(angle) + v * MathF.Sin(angle)));
                            c.DrawLine(pen, prev, next); handles.Add((prev, next, basis[i])); prev = next;
                        }
                        continue;
                    }
                    var b = P(pivot + basis[i] * 65 / Scale(pivot));
                    if (((Vector)(b - p)).Length < 8) continue;
                    if (movingGhost || PrimitiveMove || ui.tool == "Move")
                    {
                        Vector delta = b - p;
                        var dir = delta / delta.Length;
                        var side = new Vector(-dir.Y, dir.X) * 4;
                        var stem = b - dir * Min(12, delta.Length * .55);
                        c.DrawLine(new Pen(color, lit ? 2.8 : 1.8), p + dir * 7, stem + dir);
                        Poly(c, color, b, stem + side, stem - side);
                    }
                    else
                    {
                        c.DrawLine(new Pen(color, lit ? 2.5 : 1.6), p, b);
                        c.DrawEllipse(color, null, b, 4, 4);
                    }
                    handles.Add((p, b, basis[i]));
                }
                if (movingGhost || PrimitiveMove || ui.tool == "Move")
                {
                    c.DrawEllipse(null, new Pen(ink, 3), p, 7, 7);
                    c.DrawEllipse(null, new Pen((drag && axis == default) || hoverCenter ? gold : Brushes.White, 1.6), p, 7, 7);
                }
                else if (ui.tool == "Scale")
                {
                    c.DrawRectangle(centerActive ? gold : Brushes.White, new Pen(ink, 1.5),
                        new Rect(p.X - 6, p.Y - 6, 12, 12));
                }
                else
                {
                    c.DrawEllipse(ballActive ? gold : Brushes.White, new Pen(ink), p, 3, 3);
                    c.DrawEllipse(null, new Pen(centerActive && !ballActive ? gold : ink, 1), p, OuterRadius, OuterRadius);
                }
            }
        }
        if (!movingGhost && !Creating && ui.Mode == MainView.PhysicsMode.Off)
            foreach (var margin in MarginHandles())
                c.DrawEllipse(Brushes.White, new Pen(ink, 1.4), margin.Point, 5, 5);
        if (IsPointerOver && Creating)
        {
            if (ui.tool is "Cube" or "Trapezoid")
            {
                var origin = Placement(mouse);
                V Corner(int i) => Blocks.Corner(i, new V(30), ui.tool == "Trapezoid" ? 15 : 0);
                if (ui.scene.Ground) origin.Y = Max(15,origin.Y);
                var pen = new Pen(ink, 1.25);
                for (int i = 0; i < 8; i++) for (int bit = 1; bit <= 4; bit <<= 1)
                    if ((i & bit) == 0) c.DrawLine(pen, P(origin + Corner(i)), P(origin + Corner(i | bit)));
            }
            else if (ui.tool.StartsWith("Create ", StringComparison.Ordinal))
            {
                var origin = Placement(mouse);
                if (ui.scene.Ground) origin.Y = Max(ui.tool == "Create Capsule" ? 4 : 0, origin.Y);
                var leftEnd = origin - Right * 15;
                var rightEnd = origin + Right * 15;
                if (ui.tool == "Create Tetrahedron")
                {
                    var corners = Creation.TetrahedronPoints(origin, ui.scene.Ground);
                    var pen = new Pen(ink,1.7);
                    for (int i=0;i<corners.Length;i++)
                    {
                        var point = P(corners[i]);
                        for (int j=0;j<i;j++) c.DrawLine(pen,point,P(corners[j]));
                        c.DrawEllipse(ink,null,point,4,4);
                    }
                }
                else if (ui.tool == "Create Capsule")
                {
                    BeginOverlay();
                    picker.Capsule(leftEnd, rightEnd, 4, 4);
                    picker.Present(c, new Rect(Bounds.Size));
                }
                else if (ui.tool is "Create Edges" or "Create Muscle" or "Create Triangle")
                {
                    var pen = new Pen(ui.tool == "Create Muscle" ? Brushes.Red : ink, 1.7);
                    c.DrawLine(pen, P(leftEnd), P(rightEnd));
                    if (ui.tool == "Create Triangle")
                    {
                        var tip = P(origin + Up * 26);
                        c.DrawLine(pen, P(leftEnd), tip);
                        c.DrawLine(pen, P(rightEnd), tip);
                    }
                }
                else if (ui.tool == "Create Center of Mass") DrawMass(c, origin, false);
                else c.DrawEllipse(ink, null, P(origin), 4, 4);
            }
            else if (ui.tool == "Capsule tool" && Hit(mouse).Item2 is { Type: "Edge" } edge)
            {
                var points = ui.Positions(ui.model);
                BeginOverlay();
                picker.Capsule(points[edge["End1"]], points[edge["End2"]], 4, 4);
                picker.Present(c, new Rect(Bounds.Size));
            }
            else c.DrawEllipse(Brushes.Black, null, mouse, 4, 4);
            if (ui.tool == "Triangle tool" && ui.chain.Count >= 2)
            {
                var startPoint = P(ui.chain[^2].Position);
                var b = P(ui.chain[^1].Position);
                Poly(c, new SolidColorBrush(Color.FromArgb(45, 55, 110, 200)), startPoint, b, mouse);
                c.DrawLine(new Pen(Brushes.RoyalBlue, 2), startPoint, b);
            }
            foreach (var x in ui.chain.TakeLast(ui.tool == "Triangle tool" ? 2 : 1)) c.DrawLine(new Pen(ui.tool == "Muscle" ? Brushes.Red : ink, 1.7), P(x.Position), mouse);
        }
        if (ui.IntervalEditing)
            c.DrawRectangle(null,new Pen(Brush.Parse("#B34936"),2),new Rect(1,1,W-2,H-2));
        if (Show("Trajectory Path")) DrawTrails(c); else if (trailImage != null) ReleaseTrails();
        (ortho ? orthoLabel : perspectiveLabel).Draw(c, new Point(13, 10));
        // The square supplies all four arrow bases. Draw each shared edge once.
        double Align(double n) => (Math.Floor(n * displayScale) + .5) / displayScale;
        var a = new Point(Align(Nav.X), Align(Nav.Y));
        double half = Math.Round(9 * displayScale) / displayScale;

        c.DrawRectangle(null, navPen, new(a.X - half, a.Y - half, 2 * half, 2 * half));
        foreach (var v in directions)
        {
            Vector k = new(-v.Y * half, v.X * half);
            var tip = a + v * (2 * half);
            c.DrawLine(navPen, a + v * half + k, tip);
            c.DrawLine(navPen, a + v * half - k, tip);
        }
    }

    GpuSurface? gpu;
    bool software = !OperatingSystem.IsWindows() || Environment.GetEnvironmentVariable("GTS_RENDERER") == "cpu";
    internal string Renderer => gpu?.Renderer ?? "CPU";
    readonly DispatcherTimer settle = new() { Interval = TimeSpan.FromMilliseconds(180) };
    void CameraMoved()
    {
        if (software && !ui.Playing)
        {
            settle.Stop();
            settle.Start();
        }
        ui.RequestFrame(this);
    }
    float PixelRatio()
    {
        float native = (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        // Reserve software supersampling for static scenes. At 2x each animated
        // frame otherwise clears and copies four times as many pixels.
        return software && native < 1.5 && W * H < 1300000 && !ui.Playing && ui.Mode != MainView.PhysicsMode.Live &&
            !settle.IsEnabled && !turning.IsRunning && !recorded &&
            !ui.scene.Models.Any(m => m.Parts.Any(p => p.LastFrame >= 0)) ? 2 : native;
    }
    long rendered = -1;
    (Model model, Dictionary<string, Element> items, Dictionary<string, V> positions)[] models = [];
    readonly List<(Point point, float depth, bool selected, bool cloth)> nodeDots = [];
    static readonly IBrush nodeInk = Brush.Parse("#090909"), nodeBorder = Brush.Parse("#111111"), nodeSelected = Brush.Parse("#FFD000");
    readonly List<Point> fixedPoints = [];
    readonly HashSet<Element> macroChildren = [];
    readonly List<Point> childPoints = [];
    static readonly Pen childOutline = new(ink, 3.5), childRing = new(Brushes.DeepSkyBlue, 2);
    readonly List<(V position, bool active)> markers = [];
    void DrawScene(DrawingContext context)
    {
        // A hover, marquee or creation preview changes only the overlay. Reuse the
        // resolved bitmap rather than submitting geometry and reading it back again.
        float ratio = PixelRatio();
        if (rendered == ui.Revision && dpi == ratio &&
            view == ((int)Ceiling(W * ratio), (int)Ceiling(H * ratio), center, zoom, pitch, yaw, ortho))
        {
            DrawBackground(context);
            if (gpu != null) gpu.Redisplay(context, new Rect(Bounds.Size));
            else surface.Redisplay(context, new Rect(Bounds.Size));
            DrawMarkers(context); return;
        }
        if (!software)
        {
            try
            {
                if (gpu == null) { gpu = new(); gpu.Initialize(); }
                gpu.Enter();
                try { depth.Gpu = gpu; RenderScene(context); }
                finally { depth.Gpu = null; gpu.Leave(); }
                return;
            }
            catch (Exception ex)
            {
                gpu?.Dispose(); gpu = null; software = true; ResetGhosts();
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }
        RenderScene(context);
    }
    readonly List<(Model model, Element item, Point point)> massTargets = [];
    readonly List<(Model owner, Point point)> computedTargets = [];
    static readonly IBrush massBlue = Brush.Parse("#3043BC");
    static readonly Pen dropPen = new(Brush.Parse("#903043BC"), 1, dashStyle: DashStyle.Dash);
    static V Ground(V position) => new(position.X, 0, position.Z);
    static V? WeightedCenter(IEnumerable<Element> nodes, Dictionary<string, V> positions)
    {
        double total = 0, x = 0, y = 0, z = 0;
        foreach (var node in nodes.Where(e => e.Type == "Node"))
        {
            double mass = node.F("Mass", 1);
            var p = positions[node.Name];
            total += mass; x += p.X * mass; y += p.Y * mass; z += p.Z * mass;
        }
        return total > 0 ? new V((float)(x / total), (float)(y / total), (float)(z / total)) : null;
    }
    void DrawMass(DrawingContext c, V position, bool active)
    {
        var point = P(position);
        var ground = Ground(position);
        var foot = P(ground);
        var marker = new Pen(active ? gold : massBlue, 1.55);
        var groundPen = new Pen(massBlue, 1.25);
        if (((Vector)(point - foot)).Length > 12)
        {
            c.DrawLine(dropPen, point, foot);
            // Project a cross in the XZ plane, independent of the shadow angle.
            float size = 12 / Scale(ground);
            var dx = V.UnitX * size; var dz = V.UnitZ * size;
            c.DrawLine(groundPen, P(ground - dx), P(ground + dx));
            c.DrawLine(groundPen, P(ground - dz), P(ground + dz));
            if (Abs(Forward.Y) < .06f) c.DrawLine(groundPen, new(foot.X, foot.Y - 4), new(foot.X, foot.Y + 4));
        }
        c.DrawEllipse(null, marker, point, 8, 8);
        c.DrawLine(marker, new(point.X - 14, point.Y), new(point.X + 14, point.Y));
        c.DrawLine(marker, new(point.X, point.Y - 14), new(point.X, point.Y + 14));
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void RenderScene(DrawingContext context)
    {
        dpi = PixelRatio();
        int width = (int)Ceiling(W * dpi), height = (int)Ceiling(H * dpi);
        if (rendered != ui.Revision)
        {
            models = ui.scene.Models.Select(m => (m, ui.RenderIndex(m), ui.Positions(m))).ToArray();
            // Track the displayed pose, including playback subframes and physics.
            // Keep the projection stable while manipulating a point with the mouse.
            if (!drag && ui.FollowPoints is { } target)
            {
                var pose = models.First(x => x.model == target.owner).positions;
                center = followOffset + target.points.Aggregate(V.Zero, (sum, p) => sum + pose[p.Name]) / target.points.Length;
            }
        }
        var next = (width, height, center, zoom, pitch, yaw, ortho);
        if (view != next)
        {
            projected = null;
            ghosts.Clear(); cachedRuns = 0;
            gpu?.CameraChanged();
            view = next;
        }
        gpu?.Begin(width, height, zoom * dpi, ortho);
        depth.Begin(width, height, center, Right, Up, Forward, zoom * dpi, ortho, Show("Silhouette Mode"), aligned: Aligned);
        // A camera move changes projections only. Scene edits and animation ticks advance Revision.
        if (rendered != ui.Revision)
        {
            ClearPose();
            foreach (var (m, items, pos) in models)
            {
                DrawPose(m, items, pos, false, prepare: true);
                PrepareRig(m, items, pos);
            }
        }
        int now = ui.scene.Frame;
        if (Show("Shadow"))
        {
            depth.BeginMask(47, ui.sun.Slope);
            DrawFigures();
        }
        if (ui.onion != 0)
        {
            var animated = models.Where(entry => entry.model.Parts.Any(p => p.Layer && p.LastFrame >= 0)).ToArray();
            int last = animated.SelectMany(entry => entry.model.Parts).Select(p => p.LastFrame).DefaultIfEmpty(-1).Max();
            foreach (int f in GhostFrames(last))
            {
                int alpha = ui.onion == 3 ? Max(10, 70 / (1 + Abs(now - f) / 3)) : 62;
                if (gpu == null && ghosts.TryGetValue(f, out var saved)) { depth.Replay(saved, alpha); continue; }
                bool capture = cachedRuns < 2_000_000 && ghosts.Count < 4096 && !right && !turning.IsRunning;
                depth.BeginMask(alpha, capture: capture);
                if (gpu?.Replay(f) == true) continue;
                foreach (var (m, items, _) in animated) DrawPose(m, items, m.Positions(f), rigFallback: true);
                gpu?.Flush(f);
                if (gpu == null && capture) { ghosts[f] = depth.Capture(); cachedRuns += ghosts[f].Length; }
            }
        }
        depth.Solid();
        // Share the scene depth buffer. Draw the correction first so it wins
        // exact ties with the original pose without tinting nearer surfaces.
        if (ui.DisplayPreview(now) is { } preview && ui.PreviewGeometry is { Figures.Count: > 0 } geometry)
        {
            depth.PreviewMaterial = true;
            try { DrawPose(ui.model,ui.RenderIndex(ui.model),preview,false,previewFigures:geometry.Figures); }
            finally { depth.PreviewMaterial = false; }
        }
        DrawFigures();
        if (Show("Edges") || Show("Muscles"))
        {
            if (Show("Silhouette Mode"))
            {
                depth.Solid(true);
                DrawLinks(true);
            }
            depth.Solid(true);
            DrawLinks(false);
        }
        // Let the GPU resolve the samples while we prepare the floor and markers.
        gpu?.BeginResolve();
        DrawBackground(context);
        nodeDots.Clear(); fixedPoints.Clear(); childPoints.Clear(); markers.Clear(); massTargets.Clear(); computedTargets.Clear();
        if (Show("Nodes") && (!ui.PickingPivot || ui.PickingSource))
        {
            float distance = (float)(H * 1.45) / zoom;
            var forward = Forward;
            foreach (var (node, position, pinned) in nodes)
            {
                float z = V.Dot(position - center, forward);
                if (!ortho && z + distance < DepthSurface.NearPlane(distance)) continue;
                var point = P(position);
                if (point.X < -7 || point.X > W + 7 || point.Y < -7 || point.Y > H + 7) continue;
                nodeDots.Add((point, z, ui.selected.Contains(node), node.F("Cloth") != 0));
                if (pinned) fixedPoints.Add(point);
                if (macroChildren.Contains(node)) childPoints.Add(point);
            }
        }
        foreach (var (model, node, position) in centersOfMass)
        {
            markers.Add((position, node != null && ui.selected.Contains(node)));
            if (node == null) computedTargets.Add((model, P(position)));
            else massTargets.Add((model, node, P(position)));
        }
        nodeDots.Sort(static (a, b) => b.depth.CompareTo(a.depth));
        depth.Present(context, new Rect(Bounds.Size));
        rendered = ui.Revision;
        DrawMarkers(context);
    }
    void DrawMarkers(DrawingContext context)
    {
        bool contrast = Show("Silhouette Mode");
        if (contrast)
            foreach (var dot in nodeDots)
            {
                double radius = dot.selected ? 5 : 4;
                context.DrawEllipse(dot.selected ? nodeSelected : nodeBorder, null, dot.point, radius, radius);
            }
        foreach (var dot in nodeDots)
        {
            double radius = dot.selected ? 4 : 2.8;
            if (dot.cloth && dot.selected) context.DrawEllipse(nodeSelected, null, dot.point, 6, 6);
            context.DrawEllipse(dot.cloth ? Brushes.Red : dot.selected ? nodeSelected : contrast ? Brushes.White : nodeInk, null, dot.point, radius, radius);
        }
        // Keep the center visible for selection and cloth colors.
        foreach (var p in childPoints)
        {
            context.DrawEllipse(null, childOutline, p, 7, 7);
            context.DrawEllipse(null, childRing, p, 7, 7);
        }
        foreach (var p in fixedPoints) context.DrawRectangle(null, fixedPen, new(p.X - 6, p.Y - 6, 12, 12));
        foreach (var (position, active) in markers) DrawMass(context, position, active);
    }
    // Preserve XML order for coincident faces. Only world-space geometry survives
    // camera moves. Shadows, projection and lighting still use the current view.
    readonly List<(Model model, Element item, int offset, V a, V b, V c)> figures = [];
    DepthSurface.Sample[] capsuleMesh = [];
    int meshLength;

    readonly List<(Model model, Element link, V a, V b)> links = [];
    readonly List<(Element node, V position, bool pinned)> nodes = [];
    readonly List<(Model model, Element? node, V position)> centersOfMass = [];

    void ClearPose()
    {
        figures.Clear(); meshLength = 0;
        links.Clear(); nodes.Clear(); macroChildren.Clear(); centersOfMass.Clear();
    }

    void PrepareRig(Model m, Dictionary<string, Element> items, Dictionary<string, V> pos)
    {
        if (m == ui.model && Show("Nodes") && !ui.PickingPivot)
        {
            foreach (var macro in ui.selected)
                if (macro.Type is "MacroNode" or "CenterOfMass")
                    foreach (var (key, name) in macro.A)
                        if (key.StartsWith("ChildNode", StringComparison.Ordinal) && items.TryGetValue(name, out var child))
                            macroChildren.Add(child);
        }
        bool hasCenter = false, showMass = Show("Center of Mass");
        foreach (var e in items.Values)
        {
            if (e.Type == "CenterOfMass")
            {
                hasCenter = true;
                if (showMass && e.F("Visible", 1) != 0) centersOfMass.Add((m, e, pos[e.Name]));
            }
            else if (e.Point && !e.IsBlock && Show("Nodes") && e.F("Visible", 1) != 0)
                nodes.Add((e, pos[e.Name], e.F("Fixed") != 0));
            else if (e.Type is "Edge" or "Muscle" && Show(e.Type == "Edge" ? "Edges" : "Muscles") &&
                     e.F("Visible", 1) != 0 && pos.TryGetValue(e["End1"], out var a) && pos.TryGetValue(e["End2"], out var b))
                links.Add((m, e, a, b));
        }
        if (showMass && !hasCenter && WeightedCenter(items.Values, pos) is V computed)
            centersOfMass.Add((m, null, computed));
    }

    void DrawLinks(bool border)
    {
        bool contrast = Show("Silhouette Mode");
        foreach (var (model, link, a, b) in links)
            DrawLink(model, link, a, b, ui.selected.Contains(link), contrast, border);
    }

    void DrawLink(Model model, Element link, V a, V b, bool active, bool contrast, bool border)
    {
        depth.Object(model, link, active);
        if (border) depth.Segment(a, b, dpi * (active ? 2.3f : 1.75f), 0x111111);
        else depth.Segment(a, b, dpi * (active ? 1.6f : .7f), link.Type == "Edge" ? contrast ? 0xffffff : 0x080808 : contrast ? 0xff6666 : 0xc32222);
    }

    void DrawFigures()
    {
        foreach (var (model, item, offset, a, b, c) in figures)
        {
            depth.Object(model, item, !item.IsBlock && ui.selected.Contains(item));
            if (offset < 0) depth.Triangle(a, b, c);
            else depth.Capsule(capsuleMesh.AsSpan(offset, DepthSurface.CapsuleSize));
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void DrawPose(Model m, Dictionary<string, Element> items, Dictionary<string, V> d, bool rigFallback, bool prepare = false,
        List<Element>? previewFigures = null)
    {
        bool surface = false;
        IEnumerable<Element> elements = previewFigures == null ? items.Values : previewFigures;
        foreach (var e in elements)
        {
            if (e.IsBlock && e.F("Visible",1) != 0)
            {
                var size = Blocks.Size(e);
                var rotation = ui.BlockRotation(m,e);
                V CornerAt(int i) => d[e.Name] + V.Transform(Blocks.Corner(Blocks.Faces[i], size, Blocks.Rise(e)),rotation);
                if (!prepare) depth.Object(m, e, ui.selected.Contains(e));
                void Face(int i, int j, int k)
                {
                    if (prepare) figures.Add((m,e,-1,CornerAt(i),CornerAt(j),CornerAt(k)));
                    else depth.Triangle(CornerAt(i),CornerAt(j),CornerAt(k));
                }
                for (int i = 0; i < Blocks.Faces.Length; i+=4) { Face(i,i+1,i+2); Face(i,i+2,i+3); }
                surface = true;
                continue;
            }
            if (e.Type is not ("Triangle" or "Capsule") || !Show(e.Type) || e.F("Visible", 1) == 0) continue;
            if (e.Type == "Triangle" && d.TryGetValue(e["Node1"], out var a) && d.TryGetValue(e["Node2"], out var b) && d.TryGetValue(e["Node3"], out var c))
            {
                if (prepare) figures.Add((m, e, -1, a, b, c));
                else { depth.Object(m, e, ui.selected.Contains(e)); depth.Triangle(a, b, c); }
                surface = true;
            }
            if (e.Type == "Capsule" && items.TryGetValue(e["Edge"], out var edge) && d.TryGetValue(edge["End1"], out var start) && d.TryGetValue(edge["End2"], out var end))
            {
                var first = V.Lerp(start, end, e.F("Margin1"));
                var last = V.Lerp(end, start, e.F("Margin2"));
                float r = Max(0, e.F("Radius1", 3)), s = Max(0, e.F("Radius2", r));
                if (prepare)
                {
                    const int size = DepthSurface.CapsuleSize;
                    if (meshLength + size > capsuleMesh.Length)
                        Array.Resize(ref capsuleMesh, Max(size * 8, capsuleMesh.Length * 2));
                    DepthSurface.BuildCapsule(first, last, r, s, capsuleMesh.AsSpan(meshLength, size));
                    figures.Add((m, e, meshLength, default, default, default));
                    meshLength += size;
                }
                else { depth.Object(m, e, ui.selected.Contains(e)); depth.Capsule(first, last, r, s); }
                surface = true;
            }
        }
        if (rigFallback && !surface) { DrawRig(m, items, d, 0); DrawRig(m, items, d, 1); }
    }
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void DrawRig(Model m, Dictionary<string, Element> items, Dictionary<string, V> d, int points, bool border = false)
    {
        bool contrast = Show("Silhouette Mode") && !picking;
        foreach (var e in items.Values)
        {
            if (picking && Creating && e.Type == "Muscle") continue;
            if (e.Point != (points == 1) || e.F("Visible", 1) == 0) continue;
            bool active = ui.selected.Contains(e);
            if (e.Point)
            {
                bool com = e.Type == "CenterOfMass";
                if (com || e.IsBlock || !Show("Nodes")) continue;
                depth.Object(m, e, active);
                if (border) depth.Segment(d[e.Name], d[e.Name], dpi * (active ? 5 : 4), 0x111111);
                else depth.Segment(d[e.Name], d[e.Name], dpi * (active ? 4 : 2.8f), e.F("Cloth") != 0 ? 0xff0000 : contrast ? 0xffffff : 0x090909);
            }
            else if (e.Type is "Edge" or "Muscle" && Show(e.Type == "Edge" ? "Edges" : "Muscles") && d.TryGetValue(e["End1"], out var a) && d.TryGetValue(e["End2"], out var b))
            {
                DrawLink(m, e, a, b, active, contrast, border);
            }
        }
    }
}
