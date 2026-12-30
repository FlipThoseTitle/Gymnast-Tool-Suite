using static System.Math;
namespace Gymnast_Tool_Suite.Views;

internal partial class Viewport : Surface
{
    static readonly RadialGradientBrush ballBrush = new()
    {
        GradientOrigin = new RelativePoint(.32, .27, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Color.FromArgb(86, 238, 238, 238), 0),
            new GradientStop(Color.FromArgb(60, 125, 125, 125), .6),
            new GradientStop(Color.FromArgb(98, 72, 72, 72), 1)
        ]
    };
    readonly MainView ui;
    float yaw, pitch, zoom = 2;
    V center = new(0, 65, 0);
    bool ortho;
    Point mouse = new(-100, -100);
    public Viewport(MainView owner, int i)
    {
        settle.Tick += (_, _) => { settle.Stop(); InvalidateVisual(); };
        turn.Tick += AnimateTurn; ui = owner; Focusable = true; ClipToBounds = true; Margin = new(1.5); DetachedFromVisualTree += (_, _) => { rendered = -1; models = []; ReleaseTrails(); surface.Dispose(); picker.Dispose(); turn.Stop(); settle.Stop(); gpu?.Dispose(); gpu = null; };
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
    Point P(V v) => new(W / 2 + V.Dot(v - center, Right) * Scale(v), H / 2 - V.Dot(v - center, Up) * Scale(v));
    V World(Point p, V origin) => origin + (Right * (float)(p.X - P(origin).X) - Up * (float)(p.Y - P(origin).Y)) / Scale(origin);
    readonly Dictionary<int, DepthSurface.Run[]> ghosts = [];
    (int w, int h, V target, float zoom, float pitch, float yaw, bool orthographic) view;
    int cachedRuns;
    public void ResetGhosts() { gpu?.Invalidate(); ghosts.Clear(); cachedRuns = 0; }
    IEnumerable<int> GhostFrames(int last)
    {
        int now = ui.scene.Frame;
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
            var last = m.Parts.Select(p => p.Keys.Count == 0 ? -1 : p.Keys.Keys[^1]).DefaultIfEmpty(-1).Max();
            foreach (var f in GhostFrames(last))
            {
                var positions = m.Positions(f);
                if (positions.Count == 0) continue;
                pts.Add(positions.Values.Aggregate(V.Min)); pts.Add(positions.Values.Aggregate(V.Max));
            }
        }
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
    bool Show(string n) => ui.show.Contains(n);
    void GroundLine(DrawingContext c, Pen pen, V a, V b)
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
    public override void Render(DrawingContext c)
    {
        handles.Clear(); gizmo = null;
        c.DrawRectangle(Brushes.White, null, new Rect(Bounds.Size));
        double horizon = ortho && !Aligned ? (Forward.Y < 0 ? 0 : H) : ortho ? P(default).Y : H / 2 - Tan(pitch) * H * 1.45;
        bool inverted = MathF.Cos(pitch) < -.001f;
        if (Abs(Forward.Y) > .9999f || ortho && !Aligned && Abs(Forward.Y) > .0001f)
            horizon = (Forward.Y < 0) != inverted ? 0 : H;
        horizon = Clamp(horizon, 0, H);
        c.DrawRectangle(Brush.Parse("#C8C8C8"), null, inverted ? new Rect(0, 0, W, horizon) : new Rect(0, horizon, W, H - horizon));
        if (Show("Grid"))
        {
            var grid = new Pen(Brush.Parse(ortho ? "#85939393" : "#939393"), .8);
            var perimeter = new Pen(Brush.Parse("#858585"), 1.15);
            if (ortho && Aligned)
            {
                var origin = P(default); double gap = zoom * 10; while (gap < 12) gap *= 5;
                for (double x = origin.X % gap; x < W; x += gap) c.DrawLine(grid, new(x, 0), new(x, H));
                for (double y = origin.Y % gap; y < H; y += gap) c.DrawLine(grid, new(0, y), new(W, y));
            }
            else for (int i = -150; i <= 150; i += 10)
            {
                GroundLine(c, Abs(i) == 150 ? perimeter : grid, new(i, 0, -100), new(i, 0, 100));
                if (Abs(i) <= 100) GroundLine(c, Abs(i) == 100 ? perimeter : grid, new(-150, 0, i), new(150, 0, i));
            }
        }
        if (horizon > 0 && horizon < H)
            c.DrawLine(new Pen(Brush.Parse("#949494"), 1.25), new(0, horizon), new(W, horizon));
        if (Show("Origin Axis")) for (int i = 0; i < 3; i++)
        {
            var tip = P(axes[i] * 35); c.DrawLine(new Pen(colors[i], 2), P(default), tip);
            Label(c, "XYZ"[i].ToString(), tip.X + 3, tip.Y - 9, colors[i]);
        }
        if (W < 1 || H < 1) return;
        DrawScene(c);
        if (ui.PickingPivot) { DrawPivotNodes(c); return; }
        if (Show("Trajectory Path")) DrawTrails(c); else if (trailImage != null) ReleaseTrails();
        if (boxing && ((Vector)(mouse - down)).Length > 3)
            c.DrawRectangle(Brush.Parse("#223A7ACF"), new Pen(Brush.Parse("#245798"), 1, dashStyle: DashStyle.Dash), Box);
        if (drag && recorded && moving.Count == 1 && ui.tool is "Move" or "Select")
        {
            var actual = P(moving.First().Position);
            c.DrawLine(new Pen(colors[2], 1), actual, mouse);
            c.DrawEllipse(null, new Pen(colors[2], 1), actual, 10, 10);
        }
        if (ui.tool is "Move" or "Rotate" or "Scale" && ui.selected.Any(x => x.F("Visible", 1) != 0))
        {
            var set = ui.model.Vertices(ui.selected);
            if (set.Count > 0)
            {
                var pivot = ui.Pivot(set); var p = P(pivot); gizmo = p;
                bool centerActive = drag ? axis == default : hoverCenter;
                bool ballActive = drag ? trackball : hoverBall;
                if (ui.tool == "Rotate")
                    c.DrawEllipse(ballBrush, new Pen(ballActive ? gold : Brushes.Gray, ballActive ? 1.6 : .8),
                        p, BallRadius, BallRadius);
                for (int i = 0; i < 3; i++)
                {
                    bool lit = (drag ? axis : hover) == axes[i];
                    var color = lit ? gold : colors[i];
                    if (ui.tool == "Rotate")
                    {
                        var u = axes[(i + 1) % 3]; var v = axes[(i + 2) % 3];
                        float radius = 63 / Scale(pivot);
                        var prev = P(pivot + u * radius);
                        var pen = new Pen(color, lit ? 2 : 1.2);
                        for (int j = 1; j <= 72; j++)
                        {
                            float angle = MathF.Tau * j / 72;
                            var next = P(pivot + radius * (u * MathF.Cos(angle) + v * MathF.Sin(angle)));
                            c.DrawLine(pen, prev, next); handles.Add((prev, next, axes[i])); prev = next;
                        }
                        continue;
                    }
                    var b = P(pivot + axes[i] * 65 / Scale(pivot));
                    if (((Vector)(b - p)).Length < 8) continue;
                    if (ui.tool == "Move")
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
                    handles.Add((p, b, axes[i]));
                }
                if (ui.tool == "Move")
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
                    c.DrawEllipse(null, new Pen(centerActive && !ballActive ? gold : ink, 1), p, 71, 71);
                }
            }
        }
        if (IsPointerOver && Creating)
        {
            if (ui.tool == "Cube")
            {
                var origin = Placement(mouse);
                var pen = new Pen(ink, 1.25);
                for (int i = 0; i < 8; i++) for (int bit = 1; bit <= 4; bit <<= 1)
                    if ((i & bit) == 0) c.DrawLine(pen, P(origin + Corner(i)), P(origin + Corner(i | bit)));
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
        Label(c, ortho ? "Orthographic" : "Perspective", 13, 10);
        // The square supplies all four arrow bases. Draw each shared edge once.
        double displayScale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        double Align(double n) => (Math.Floor(n * displayScale) + .5) / displayScale;
        var a = new Point(Align(Nav.X), Align(Nav.Y));
        double half = Math.Round(9 * displayScale) / displayScale;
        var navPen = new Pen(ink, .9);
        c.DrawRectangle(null, navPen, new(a.X - half, a.Y - half, 2 * half, 2 * half));
        foreach (var v in new Vector[] { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) })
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
        InvalidateVisual();
    }
    float PixelRatio()
    {
        float native = (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1);
        // Reserve software supersampling for static scenes. At 2x each animated
        // frame otherwise clears and copies four times as many pixels.
        return software && native < 1.5 && W * H < 1300000 && !ui.Playing &&
            !settle.IsEnabled && !turn.IsEnabled && !recorded &&
            !ui.scene.Models.Any(m => m.Parts.Any(p => p.Keys.Count != 0)) ? 2 : native;
    }
    long rendered = -1;
    (Model model, Dictionary<string, Element> items, Dictionary<string, V> positions)[] models = [];
    readonly List<(Point point, float depth, bool selected)> nodeDots = [];
    static readonly IBrush nodeInk = Brush.Parse("#090909"), nodeBorder = Brush.Parse("#111111"), nodeSelected = Brush.Parse("#FFD000");
    readonly List<Point> fixedPoints = [];
    readonly List<(V position, bool active)> markers = [];
    void DrawScene(DrawingContext context)
    {
        // A hover, marquee or creation preview changes only the overlay. Reuse the
        // resolved bitmap rather than submitting geometry and reading it back again.
        float ratio = PixelRatio();
        if (rendered == ui.Revision && dpi == ratio &&
            view == ((int)Ceiling(W * ratio), (int)Ceiling(H * ratio), center, zoom, pitch, yaw, ortho))
        {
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

    void RenderScene(DrawingContext context)
    {
        dpi = PixelRatio();
        int width = (int)Ceiling(W * dpi), height = (int)Ceiling(H * dpi);
        var next = (width, height, center, zoom, pitch, yaw, ortho);
        if (view != next)
        {
            projected = null;
            ghosts.Clear(); cachedRuns = 0;
            gpu?.CameraChanged();
            view = next;
        }
        gpu?.Begin(width, height, zoom * dpi, ortho);
        depth.Begin(width, height, center, Right, Up, Forward, zoom * dpi, ortho, Show("Silhouette Mode"));
        // A camera move changes projections only. Scene edits and animation ticks advance Revision.
        if (rendered != ui.Revision)
            models = ui.scene.Models.Select(m => (m, m.Index(), ui.Positions(m))).ToArray();
        int now = ui.scene.Frame;
        if (Show("Shadow"))
        {
            depth.BeginMask(47, ui.sun.Slope);
            foreach (var (m, items, pos) in models) DrawPose(m, items, pos, rigFallback: false);
        }
        if (ui.onion != 0)
        {
            var animated = models.Where(entry => entry.model.Parts.Any(p => p.Layer && p.Keys.Count > 0)).ToArray();
            int last = animated.SelectMany(entry => entry.model.Parts).Select(p => p.Keys.Count == 0 ? -1 : p.Keys.Keys[^1]).DefaultIfEmpty(-1).Max();
            foreach (int f in GhostFrames(last))
            {
                int alpha = ui.onion == 3 ? Max(10, 70 / (1 + Abs(now - f) / 3)) : 62;
                if (gpu == null && ghosts.TryGetValue(f, out var saved)) { depth.Replay(saved, alpha); continue; }
                bool capture = cachedRuns < 2_000_000 && ghosts.Count < 4096 && !right && !turn.IsEnabled;
                depth.BeginMask(alpha, capture: capture);
                if (gpu?.Replay(f) == true) continue;
                foreach (var (m, items, _) in animated) DrawPose(m, items, m.Positions(f), rigFallback: true);
                gpu?.Flush(f);
                if (gpu == null && capture) { ghosts[f] = depth.Capture(); cachedRuns += ghosts[f].Length; }
            }
        }
        depth.Solid();
        foreach (var (m, items, pos) in models) DrawPose(m, items, pos, false);
        if (Show("Edges") || Show("Muscles"))
        {
            if (Show("Silhouette Mode"))
            {
                depth.Solid(true);
                foreach (var (m, items, pos) in models) DrawRig(m, items, pos, 0, true);
            }
            depth.Solid(true);
            foreach (var (m, items, pos) in models) DrawRig(m, items, pos, 0);
        }
        depth.Present(context, new Rect(Bounds.Size));
        rendered = ui.Revision; nodeDots.Clear(); fixedPoints.Clear(); markers.Clear(); massTargets.Clear(); computedTargets.Clear();
        foreach (var (m, items, pos) in models)
        {
            // Nodes are always in front of the rig. Project once, then reuse these
            // dots on overlay redraws without another depth clear or GPU readback.
            if (Show("Nodes") && !ui.PickingPivot)
            {
                float distance = (float)(H * 1.45) / zoom;
                foreach (var node in items.Values)
                {
                    if (!node.Point || node.Type == "CenterOfMass" || node.F("Visible", 1) == 0) continue;
                    var position = pos[node.Name];
                    float z = V.Dot(position - center, Forward);
                    if (!ortho && z + distance < DepthSurface.NearPlane(distance)) continue;
                    var point = P(position);
                    if (point.X < -7 || point.X > W + 7 || point.Y < -7 || point.Y > H + 7) continue;
                    nodeDots.Add((point, z, ui.selected.Contains(node)));
                    if (node.F("Fixed") != 0) fixedPoints.Add(point);
                }
            }
            if (!Show("Center of Mass")) continue;
            var centers = items.Values.Where(e => e.Type == "CenterOfMass").ToArray();
            foreach (var node in centers.Where(e => e.F("Visible", 1) != 0))
            {
                var position = pos[node.Name];
                markers.Add((position, ui.selected.Contains(node)));
                massTargets.Add((m, node, P(position)));
            }
            if (centers.Length == 0 && WeightedCenter(items.Values, pos) is V computed) { computedTargets.Add((m, P(computed))); markers.Add((computed, false)); }
        }
        nodeDots.Sort(static (a, b) => b.depth.CompareTo(a.depth));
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
            context.DrawEllipse(dot.selected ? nodeSelected : contrast ? Brushes.White : nodeInk, null, dot.point, radius, radius);
        }
        foreach (var p in fixedPoints) context.DrawRectangle(null, new Pen(Brushes.Red, 1.4), new(p.X - 6, p.Y - 6, 12, 12));
        foreach (var (position, active) in markers) DrawMass(context, position, active);
    }
    void DrawPose(Model m, Dictionary<string, Element> items, Dictionary<string, V> d, bool rigFallback)
    {
        bool surface = false;
        foreach (var e in items.Values)
        {
            if (e.Type is not ("Triangle" or "Capsule") || !Show(e.Type) || e.F("Visible", 1) == 0) continue;
            if (e.Type == "Triangle" && d.TryGetValue(e["Node1"], out var a) && d.TryGetValue(e["Node2"], out var b) && d.TryGetValue(e["Node3"], out var c))
            {
                depth.Object(m, e, ui.selected.Contains(e)); depth.Triangle(a, b, c); surface = true;
            }
            if (e.Type == "Capsule" && items.TryGetValue(e["Edge"], out var edge) && d.TryGetValue(edge["End1"], out var start) && d.TryGetValue(edge["End2"], out var end))
            {
                depth.Object(m, e, ui.selected.Contains(e));
                float r = Max(0, e.F("Radius1", 3));
                depth.Capsule(V.Lerp(start, end, e.F("Margin1")), V.Lerp(end, start, e.F("Margin2")), r, Max(0, e.F("Radius2", r))); surface = true;
            }
        }
        if (rigFallback && !surface) { DrawRig(m, items, d, 0); DrawRig(m, items, d, 1); }
    }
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
                if (com || !Show("Nodes")) continue;
                depth.Object(m, e, active);
                if (border) depth.Segment(d[e.Name], d[e.Name], dpi * (active ? 5 : 4), 0x111111);
                else depth.Segment(d[e.Name], d[e.Name], dpi * (active ? 4 : 2.8f), contrast ? 0xffffff : 0x090909);
            }
            else if (e.Type is "Edge" or "Muscle" && Show(e.Type + "s") && d.TryGetValue(e["End1"], out var a) && d.TryGetValue(e["End2"], out var b))
            {
                depth.Object(m, e, active);
                if (border) depth.Segment(a, b, dpi * (active ? 2.3f : 1.75f), 0x111111);
                else depth.Segment(a, b, dpi * (active ? 1.6f : .7f), e.Type == "Edge" ? contrast ? 0xffffff : 0x080808 : contrast ? 0xff6666 : 0xc32222);
            }
        }
    }
}
