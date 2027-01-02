using static System.Math;
using System.Numerics;
using Vector = Avalonia.Vector;
namespace Gymnast_Tool_Suite.Views;

internal partial class Viewport
{
    Point down, last;
    const double BallRadius = 65, OuterRadius = 86;
    readonly record struct MarginHandle(Element Capsule, string Key, Point Point, V Start, V End, float Value);
    MarginHandle? grabbedMargin;
    Element? resizing, block;
    Func<V,V,V>? intervalChange;
    IPointer? intervalPointer;
    string? intervalSnapshot;
    string? geometrySnapshot;
    bool intervalFree;

    internal bool CancelIntervalDrag(Key key)
    {
        if (intervalPointer == null) return false;
        if (key != Key.Escape) return true;
        var pointer = intervalPointer;
        intervalPointer = null;
        drag = recorded = false;
        intervalChange = null;
        lastClickTool = null;
        intervalSnapshot = null;
        foreach (var (node,point) in initial) node.Position = point;
        pointer.Capture(null);
        ui.Draw();
        return true;
    }
    V blockSize;
    float blockRise;
    float radius1, radius2;

    IEnumerable<MarginHandle> MarginHandles()
    {
        if (ui.selected.Count != 1 || ui.selected.First() is not { Type: "Capsule" } cap || cap.F("Visible", 1) == 0 ||
            !ui.RenderIndex(ui.model).TryGetValue(cap["Edge"], out var edge)) yield break;
        var positions = ui.Positions(ui.model);
        if (!positions.TryGetValue(edge["End1"], out var a) || !positions.TryGetValue(edge["End2"], out var b)) yield break;
        yield return new(cap, "Margin1", P(V.Lerp(a, b, cap.F("Margin1"))), a, b, cap.F("Margin1"));
        yield return new(cap, "Margin2", P(V.Lerp(b, a, cap.F("Margin2"))), b, a, cap.F("Margin2"));
    }

    float ProjectDrag(Point origin, Point target)
    {
        Vector line = target - origin, motion = mouse - down;
        return (float)((motion.X * line.X + motion.Y * line.Y) / Max(.001, line.Length * line.Length));
    }

    internal bool BusyEditing => drag || boxing || right || EditingTrail || MovingPreview;
    bool drag, recorded, trackball, hoverBall;
    Quaternion freeRotation;
    Dictionary<Element,Quaternion> initialRotations = [];
    Quaternion RollBall(Vector motion)
    {
        // Roll around the in-plane axis perpendicular to each drag segment.
        // Accumulate segments so a curved stroke can rotate about multiple axes.
        if (motion.Length < .0001) return freeRotation;
        var spin = V.Normalize(V.Cross(-Forward, Right * (float)motion.X - Up * (float)motion.Y));
        var step = Quaternion.CreateFromAxisAngle(spin, (float)(motion.Length / BallRadius));
        return Quaternion.Normalize(step * freeRotation);
    }
    float RingAngle(Vector start, Vector end)
    {
        float facing = axis == default ? 1 : V.Dot(axis, Forward);
        if (Abs(facing) <= .15f)
        {
            // An edge-on ring projects to a line. Follow its camera-facing arc.
            var tangent = V.Normalize(V.Cross(axis, -Forward));
            var motion = end - start;
            return .012f * V.Dot(tangent, Right * (float)motion.X - Up * (float)motion.Y);
        }
        // Screen Y points down, so clockwise is positive around Forward.
        double cross = start.X * end.Y - start.Y * end.X;
        double dot = start.X * end.X + start.Y * end.Y;
        return (float)Atan2(cross, dot) * MathF.Sign(facing);
    }

    V axis, pivot, hover;
    Point? gizmo;
    bool right, boxing, extendBox, hoverCenter, navigated;
    Rect Box => new(Math.Min(down.X, mouse.X), Math.Min(down.Y, mouse.Y), Abs(down.X - mouse.X), Abs(down.Y - mouse.Y));
    V Placement(Point p) => World(p, ui.chain.LastOrDefault()?.Position ?? (Abs(Forward.Y) > .9999f ? V.Zero : center));
    readonly System.Diagnostics.Stopwatch turning = new();
    float fromYaw, fromPitch, toYaw, toPitch;
    const float quarter = MathF.PI / 2;
    bool Aligned => Abs(MathF.IEEERemainder(yaw, quarter)) < .0001f && Abs(MathF.IEEERemainder(pitch, quarter)) < .0001f;
    void Turn(Vector delta)
    {
        float Step(float a, int direction) => (direction == 0 ? MathF.Round(a / quarter) :
            direction > 0 ? MathF.Floor(a / quarter + .001f) + 1 : MathF.Ceiling(a / quarter - .001f) - 1) * quarter;
        bool horizontal = Abs(delta.X) > Abs(delta.Y);
        fromYaw = yaw; fromPitch = pitch;
        toYaw = Step(turning.IsRunning ? toYaw : yaw, horizontal ? Sign(delta.X) : 0);
        toPitch = horizontal ? MathF.Round((turning.IsRunning ? toPitch : pitch) / MathF.PI) * MathF.PI :
            Step(turning.IsRunning ? toPitch : pitch, -Sign(delta.Y));
        turning.Restart(); ui.RequestFrame(this);
    }
    internal bool Turning => turning.IsRunning;
    internal bool AnimateTurn()
    {
        if (!turning.IsRunning) return false;
        float t = Min(1, (float)turning.Elapsed.TotalSeconds / .20f);
        float amount = t * t * (3 - 2 * t);
        yaw = fromYaw + (toYaw - fromYaw) * amount; pitch = fromPitch + (toPitch - fromPitch) * amount;
        if (t == 1) { yaw = MathF.IEEERemainder(toYaw, MathF.Tau); pitch = MathF.IEEERemainder(toPitch, MathF.Tau); turning.Stop(); }
        return turning.IsRunning;
    }

    (V direction, bool free, PlaneHandle plane) Handle(Point p)
    {
        if (gizmo is not Point origin || ui.tool is not ("Move" or "Rotate" or "Scale") ||
            !PreviewGizmo && ui.selected.Count == 0) return default;
        double radius = ((Vector)(p - origin)).Length;
        if (radius <= 9) return (default, true, default);
        double best = 5;
        V direction = default;
        foreach (var h in handles)
        {
            double distance = Distance(p, h.start, h.end);
            if (distance < best) { direction = h.axis; best = distance; }
        }
        // Shafts are drawn over the planes. Only the visible stroke takes
        // precedence; leave the larger picking tolerance behind the planes.
        if (best > 1.5)
            for (int i=planes.Count-1;i>=0;i--)
                if (planes[i].Contains(p)) return (default,false,planes[i]);
        return (direction, direction == default && ui.tool == "Rotate" && (radius <= BallRadius || Abs(radius - OuterRadius) < 4),default);
    }
    HashSet<Element> moving = [];
    Dictionary<Element, V> initial = [];
    bool Creating => ui.tool.StartsWith("Create ", StringComparison.Ordinal) || ui.tool is "Trapezoid" or "Node" or "Edge" or "Muscle" or "Capsule tool" or "Triangle tool" or "Cube";
    static double Distance(Point p, Point a, Point b)
    {
        Vector v = b - a;
        return ((Vector)(p - (a + v * Clamp(((p.X - a.X) * v.X + (p.Y - a.Y) * v.Y) / Max(.0001, v.Length * v.Length), 0, 1)))).Length;
    }
    (Model?, Element?) Hit(Point p)
    {
        if ((!ui.ModellingMode || ui.filter == "Free Selection") && ui.tool != "Capsule tool" && Show("Center of Mass") && (Creating || ui.filter is "Free Selection" or "Nodes Only"))
            foreach (var target in massTargets.AsEnumerable().Reverse())
                if ((!Creating || target.model == ui.model) && ((Vector)(p - target.point)).Length <= 10)
                    return (target.model, target.item);
        // Rasterize only the cursor footprint. Filtering before rasterization also
        // allows figures to be picked beneath the always-visible rig.
        int r = (int)Ceiling((ui.tool == "Select" ? 5 : 4) * dpi);
        picking = true;
        try
        {
            depth.Begin(2*r+1, 2*r+1, center, Right, Up, Forward, zoom*dpi, ortho, true);
            depth.PickRegion((int)Ceiling(W*dpi), (int)Ceiling(H*dpi), (int)(p.X*dpi), (int)(p.Y*dpi));
            var models = ui.scene.Models.Where(m => !Creating || m == ui.model).Select(m => (m, idx: m.Index(), pos: ui.Positions(m))).ToArray();
            if (!Creating && ui.filter is "Free Selection" or "Figures Only")
                foreach (var (model, idx, pos) in models) DrawPose(model, idx, pos, false);
            if (Creating ? ui.tool == "Capsule tool" : ui.filter is "Free Selection" or "Edges Only")
            {
                depth.Solid(true);
                foreach (var (model, idx, pos) in models) DrawRig(model, idx, pos, 0);
            }
            if (Creating || ui.filter is "Free Selection" or "Nodes Only")
            {
                depth.Solid(true);
                foreach (var (model, idx, pos) in models) DrawRig(model, idx, pos, 1);
            }
            return depth.Pick(r, r, r, Creating ? ui.model : null, ui.tool == "Capsule tool");
        }
        finally { picking = false; }
    }
    void BoxSelect()
    {
        var rect = Box;
        bool Included(Element e) => ui.Allows(e) && e.F("Visible", 1) != 0 &&
            (e.IsBlock || Show(e.Point ? e.Type == "CenterOfMass" ? "Center of Mass" : "Nodes" : e.Section == "Edges" ? e.Type + "s" : e.Type));
        foreach (var model in ui.scene.Models.OrderByDescending(m => m == ui.model))
        {
            var map = model.Index(); var pos = ui.Positions(model);
            bool Inside(string key) => pos.TryGetValue(key, out var v) && rect.Contains(P(v));
            bool Contains(Element e)
            {
                if (e.Point) return Inside(e.Name);
                if (e.Type == "Triangle") return Inside(e["Node1"]) && Inside(e["Node2"]) && Inside(e["Node3"]);
                if (e.Type == "Capsule" && map.TryGetValue(e["Edge"], out var link)) e = link;
                return Inside(e["End1"]) && Inside(e["End2"]);
            }
            var hits = map.Values.Where(e => Included(e) && Contains(e)).ToArray();
            if (hits.Length == 0) continue;
            ui.SelectGroup(model, hits, extendBox); return;
        }
        if (!extendBox) ui.SelectGroup(ui.model, []);
    }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        if (!EditingTrail) ZoomWheel(e.Delta.Y);
        e.Handled = true;
    }
    internal void ModelView(Key key, bool reverse)
    {
        turning.Stop();
        if (key == Key.NumPad5) ortho = !ortho;
        else if (key is Key.Decimal or Key.OemPeriod)
        {
            var points = ui.model.Vertices(ui.selected).Select(n => n.Position).ToList();
            if (points.Count == 0) Fit();
            else FitPoints(points);
        }
        else
        {
            ortho = true;
            yaw = key == Key.NumPad3 ? MathF.PI/2 : 0;
            pitch = key == Key.NumPad7 ? MathF.PI/2 : 0;
            if (reverse)
            {
                if (pitch != 0) pitch = -pitch;
                else yaw += MathF.PI;
            }
        }
        CameraMoved();
    }

    internal void ZoomWheel(double delta)
    {
        zoom = Clamp(zoom * (float)Pow(1.12, delta), .002f, 1000);
        CameraMoved();
    }
    internal void Navigate(Point diff, KeyModifiers modifiers)
    {
        if (modifiers.HasFlag(KeyModifiers.Control))
            zoom = Clamp(zoom * (float)Exp(-diff.Y * .01), .002f, 1000);
        else if (modifiers.HasFlag(KeyModifiers.Shift))
        {
            V pan = Right * (float)diff.X / zoom - Up * (float)diff.Y / zoom;
            center -= pan;
            if (ui.FollowPoints != null) followOffset -= pan;
        }
        else
        {
            yaw -= (float)diff.X * .008f;
            pitch = MathF.IEEERemainder(pitch + (float)diff.Y * .008f, MathF.Tau);
        }
        CameraMoved();
    }
    string? lastClickTool;
    Action? pendingSelection;
    void SelectNested(Model m, Element x, bool extend)
    {
        if (x.Type == "CenterOfMass") { ui.SelectChildren(m, x, keep: extend ? ui.selected.ToArray() : null); return; }
        var before = ui.CaptureSelection();
        ui.selectedSources.Clear(); ui.modelSelected = false; ui.part = m.Parts.First(p => p.Items.Contains(x));
        ui.selectedSections.Clear(); ui.joint = x; var map = m.Index();
        // Only expand the clicked branch, even when other roots are selected.
        HashSet<Element> branch = [x];
        bool more;
        do
        {
            more = false;
            foreach (var link in m.Items.Where(z => z.Type == "Edge"))
            {
                if (!map.TryGetValue(link["End1"], out var a) || !map.TryGetValue(link["End2"], out var b)) continue;
                if (a.F("Rank") > b.F("Rank")) (a, b) = (b, a);
                if (branch.Contains(a) && b.F("Rank") > a.F("Rank")) more |= branch.Add(b);
            }
        } while (more);
        if (!extend) ui.selected.Clear();
        ui.selected.UnionWith(branch);
        ui.RememberSelection(before);
        ui.Refresh();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        ui.PreviewCamera = this;
        if (MovingPreview || intervalPointer != null) { e.Handled = true; return; }
        intervalChange = null;
        pendingSelection = null;
        if (EditingTrail) { e.Handled = true; return; }
        lastPlaneDelta = default;
        Focus(); down = last = mouse = e.GetPosition(this);
        var buttons = e.GetCurrentPoint(this).Properties;
        if (buttons.IsRightButtonPressed) { turning.Stop(); right = true; navigated = false; e.Pointer.Capture(this); e.Handled = true; return; }
        bool shortcut = !PreviewGizmo && buttons.IsMiddleButtonPressed && e.KeyModifiers is (KeyModifiers.None or KeyModifiers.Control)
            && ui.tool is ("Select" or "Move" or "Rotate" or "Scale")
            && ui.selected.Any(x => x.F("Visible", 1) != 0);
        if (!buttons.IsLeftButtonPressed && !shortcut) return;
        if (ui.Mode != MainView.PhysicsMode.Live) ui.Stop();
        Vector delta = down - Nav;
        if (!shortcut && delta.Length < 22)
        {
            if (Max(Abs(delta.X), Abs(delta.Y)) < 10) ortho = !ortho;
            else Turn(delta);
            ui.RequestFrame(this); return;
        }
        trackball = false; recorded = false; drag = false; axis = default; plane = default; moving.Clear();
        if (PreviewGizmo && e.KeyModifiers!=KeyModifiers.None) { e.Handled=true; return; }
        if (!shortcut && BeginPreviewMove(e)) { e.Handled = true; return; }
        if (!shortcut && BeginTrail(e)) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool doubleClick = buttons.IsLeftButtonPressed && e.ClickCount == 2 && lastClickTool == ui.tool;
        lastClickTool = ui.tool;
        if (doubleClick && (!ui.ModellingMode || ui.filter == "Free Selection") && ui.tool != "Capsule tool" && Show("Center of Mass") && ui.filter is "Free Selection" or "Nodes Only")
        {
            foreach (var (owner, item, point) in massTargets)
                if (((Vector)(point - down)).Length <= 10) { pendingSelection = () => ui.SelectChildren(owner, item, keep: shift && owner == ui.model ? ui.selected.ToArray() : null); break; }
            foreach (var (owner, point) in computedTargets)
                if (((Vector)(point - down)).Length <= 10) { pendingSelection ??= () => ui.SelectChildren(owner, null, keep: shift && owner == ui.model ? ui.selected.ToArray() : null); break; }
        }
        grabbedMargin = null; resizing = block = null;
        if (doubleClick && (!ui.ModellingMode || pendingSelection != null))
        {
            if (pendingSelection == null && Hit(down) is ({ } owner, { Point: true, IsBlock: false } node))
                pendingSelection = () =>
                {
                    if (Creating) ui.Run("Select");
                    if (ui.model != owner) ui.Activate(owner, owner.Parts.First(p => p.Items.Contains(node)), node);
                    SelectNested(owner, node, shift);
                };
            if (pendingSelection != null) { e.Pointer.Capture(this); return; }
        }
        if (!Creating && !shortcut && ui.Mode == MainView.PhysicsMode.Off)
            foreach (var margin in MarginHandles())
                if (((Vector)(margin.Point - down)).Length <= 7)
                {
                    grabbedMargin = margin; initial = []; drag = true;
                    e.Pointer.Capture(this); return;
                }
        var handle = shift && ui.ModellingMode ? default : Handle(down);
        bool transform = shortcut || handle.free || handle.direction != default || handle.plane != default;
        if (!shortcut) { axis = handle.direction; plane = handle.plane; }
        var (m, x) = transform ? (null, null) : Hit(down);
        if (Creating)
        {
            if (ui.tool.StartsWith("Create ", StringComparison.Ordinal))
            {
                ui.Create(ui.tool, Placement(mouse), Right, Up);
                return;
            }
            if (ui.tool == "Triangle tool" && x is not { Point: true }) return;
            if (ui.tool is "Cube" or "Trapezoid")
            {
                ui.Create("Create "+ui.tool,Placement(mouse));
                return;
            }
            ui.Record(); ui.selectedSections.Clear(); ui.selectedSources.Clear(); ui.modelSelected = false; Place(x, mouse);
            if (ui.tool is "Edge" or "Muscle" or "Capsule tool" && ui.chain.Count > 0) { drag = true; e.Pointer.Capture(this); }
            ui.Refresh(); return;
        }
        if (!transform && x != null && m != null)
        {
            if (!ui.selected.Contains(x) || shift) ui.Activate(m, m.Parts.First(p => p.Items.Contains(x)), x, shift);
            else if (ui.ModellingMode && ui.selected.Count > 1 && ui.tool == "Select")
                pendingSelection = () => ui.Activate(m,m.Parts.First(p => p.Items.Contains(x)),x);
            // Select drags the hit element or its existing group without a gizmo.
            // Shift-click only changes membership, even with slight pointer motion.
            if (shift || ui.tool != "Select" && !(ui.tool == "Move" && (x.Point || ui.Mode == MainView.PhysicsMode.Live))) return;
        }
        else if (!transform)
        {
            boxing = true; extendBox = shift; e.Pointer.Capture(this); return;
        }
        if (ui.Mode == MainView.PhysicsMode.Precomputed) return;
        if (ui.Mode == MainView.PhysicsMode.Live && ui.tool is not ("Move" or "Select")) return;
        if (ui.tool == "Scale" && ui.selected.Count == 1 && ui.selected.First() is { Type: "Capsule" } cap)
        {
            resizing = cap;
            radius1 = cap.F("Radius1", 3);
            radius2 = cap.F("Radius2", radius1);
        }
        if (ui.tool == "Scale" && ui.selected.Count == 1 && ui.selected.First() is { IsBlock: true } cube)
        {
            block = cube; blockSize = Blocks.Size(cube); blockRise = Blocks.Rise(cube);
        }
        moving = ui.model.Vertices(ui.selected);
        if (ui.IntervalEditing)
        {
            // Transform physical drivers, never rewrite a derived macro's binding.
            foreach (var macro in moving.Where(n => n.Type == "MacroNode" && n.F("NodesCount") > 0).ToArray())
            {
                moving.Remove(macro);
                foreach (var child in ui.part.Nodes.Where(n => n.Type == "Node" &&
                    macro.A.Any(pair => pair.Key.StartsWith("ChildNode",StringComparison.Ordinal) && pair.Value == n.Name)))
                    moving.Add(child);
            }
            moving.IntersectWith(ui.part.Items);
        }
        moving.RemoveWhere(n => !n.IsBlock && n.F("Fixed") != 0 && !ui.selected.Contains(n));
        if (moving.Count == 0 || ui.tool is not ("Move" or "Select") && moving.Count < 2 && block == null &&
            !(ui.tool == "Rotate" && moving.First().IsBlock)) return;
        initialRotations = moving.Where(n => n.IsBlock).ToDictionary(n => n,n => n.Rotation);
        // Anchor free translation at the grabbed node's depth in perspective.
        pivot = ui.tool is "Move" or "Select" && x is { Point: true } ? x.Position : ui.Pivot(moving);
        if (ui.Mode == MainView.PhysicsMode.Live)
        {
            var pose = ui.Positions(ui.model);
            // A derived figure is grabbed through its physical child points.
            var index = ui.model.Index();
            var drivers = new HashSet<Element>();
            var visited = new HashSet<Element>();
            void AddDriver(Element n)
            {
                if (!visited.Add(n) || !n.IsBlock && n.F("Fixed") != 0 && !ui.selected.Contains(n)) return;
                if (n.Type == "CenterOfMass")
                {
                    foreach (var node in index.Values.Where(p => p.Type == "Node" && p.F("Mass",1) > 0)) AddDriver(node);
                }
                else if (n.Type != "MacroNode" || n.F("NodesCount") == 0) { drivers.Add(n); return; }
                foreach (var pair in n.A.Where(pair => pair.Key.StartsWith("ChildNode")))
                    if (index.TryGetValue(pair.Value,out var child) && child.Point) AddDriver(child);
            }
            foreach (var point in moving) AddDriver(point);
            if (drivers.Count == 0) return;
            moving = drivers;
            initial = moving.ToDictionary(n => n,n => pose[n.Name]);
            pivot = initial.Values.Aggregate(V.Zero,(sum,v) => sum+v)/moving.Count;
            if (x is { IsBlock:true } && initial.ContainsKey(x))
            {
                var origin = initial[x];
                var plane = World(down,origin);
                var eye = center - Forward*(float)(H*1.45/zoom);
                var ray = ortho ? Forward : V.Normalize(plane-eye);
                pivot = initial[x] = origin + Blocks.Grip(x,ui.BlockRotation(ui.model,x),plane-origin,ray);
            }
            foreach (var (n,at) in initial) ui.Hold(ui.model,n,at,e.Timestamp);
            drag = true; e.Pointer.Capture(this); return;
        }
        trackball = ui.tool == "Rotate" && axis == default && (shortcut || ((Vector)(down - P(pivot))).Length <= BallRadius);
        freeRotation = Quaternion.Identity;
        initial = ui.model.Items.Where(z => z.Point).ToDictionary(z => z, z => z.Position);
        if (ui.IntervalEditing && block == null && resizing == null && moving.Any(ui.part.Items.Contains))
            intervalPointer = e.Pointer;
        drag = true; e.Pointer.Capture(this);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        mouse = e.GetPosition(this); var diff = mouse - last; last = mouse;
        if (((Vector)(mouse - down)).Length >= 3) pendingSelection = null;
        if (MovingPreview) { MovePreview(mouse); e.Handled=true; return; }
        if (EditingTrail) { UpdateTrailDrag(mouse); return; }
        if (CanEditTrail) ui.RequestFrame(this);
        if (boxing) { ui.RequestFrame(this); return; }
        if (right)
        {
            // A short right click opens the menu. Only a drag controls the camera.
            if (!navigated && ((Vector)(mouse - down)).Length < 4) return;
            if (!navigated) diff = mouse - down;
            navigated = true;
            Navigate(diff, e.KeyModifiers);
            return;
        }
        if (Creating) { ui.RequestFrame(this); return; }
        if (!drag)
        {
            var h = Handle(mouse);
            bool ball = h.free && ui.tool == "Rotate" && gizmo is Point origin && ((Vector)(mouse - origin)).Length <= BallRadius;
            if (hover != h.direction || hoverCenter != h.free || hoverBall != ball || hoverPlane != h.plane)
            {
                (hover, hoverCenter, hoverPlane) = h;
                hoverBall = ball;
                ui.RequestFrame(this);
            }
            return;
        }
        if ((grabbedMargin == null && moving.Count == 0) || !recorded && ((Vector)(mouse - down)).Length < (ui.tool == "Select" ? 3 : 2)) return;
        pendingSelection = null;
        if (ui.Mode == MainView.PhysicsMode.Live)
        {
            V motion = MoveDelta(mouse);
            foreach (var (n,at) in initial) ui.Hold(ui.model,n,at+motion,e.Timestamp);
            return;
        }
        if (ui.Mode == MainView.PhysicsMode.Precomputed) return;
        if (!recorded)
        {
            if (intervalPointer != null) intervalSnapshot = ui.scene.Save();
            else if (ui.ModellingMode) geometrySnapshot = ui.scene.Save();
            else ui.Record();
            recorded = true;
        }
        if (grabbedMargin is { } margin)
        {
            float delta = ProjectDrag(P(margin.Start), P(margin.End));
            // A screen-space fraction is nonlinear along a perspective edge.
            float s = Scale(margin.Start), t = Scale(margin.End);
            float u = margin.Value * Scale(V.Lerp(margin.Start, margin.End, margin.Value)) / t + delta;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) u = Clamp(u, 0f, 1f);
            float denominator = (1 - u) * s + u * t;
            if (denominator > .001f * Math.Min(s, t))
                margin.Capsule.Set(margin.Key, u * t / denominator);
            ui.Draw(); return;
        }
        foreach (var (x, v) in initial) if (x.Position != v) x.Position = v;
        V shift = MoveDelta(mouse);
        V planeScale = plane != default && ui.tool == "Scale" ? PlaneScale(mouse) : V.One;
        var start = down - P(pivot); var end = mouse - P(pivot);
        float amount = (float)(mouse.X - down.X - mouse.Y + down.Y) * .012f;
        if (ui.tool == "Scale")
        {
            if (axis != default) amount = ProjectDrag(P(pivot), P(pivot + axis * 65 / Scale(pivot)));
            if (block != null)
            {
                float delta = MathF.Exp(Clamp(amount, -6, 6)) - 1;
                Blocks.Scale(block, blockSize, blockRise, plane != default ? planeScale :
                    V.One + (axis == default ? V.One : V.Abs(axis)) * delta,
                    plane != default || e.KeyModifiers.HasFlag(KeyModifiers.Control));
                ui.ClampEdit(ui.model,initial,block); ui.Draw(); return;
            }
            if (resizing != null)
            {
                float factor = MathF.Exp(Clamp(amount, -6, 6));
                resizing.Set("Radius1", radius1 * factor);
                resizing.Set("Radius2", radius2 * factor);
                if (ui.ModellingMode) ui.ClampEdit(ui.model,initial,targets:moving);
                ui.Draw(); return;
            }
        }
        if (ui.tool == "Rotate" && !trackball) amount = RingAngle(start, end);
        if (trackball) freeRotation = RollBall(diff);
        var rot = trackball ? freeRotation : Quaternion.CreateFromAxisAngle(axis == default ? Forward : axis, amount);
        if (ui.tool == "Rotate")
            foreach (var (primitive,rotation) in initialRotations)
                primitive.Rotation = Quaternion.Normalize(rot*rotation);
        V Change(V p) => ui.tool switch
        {
            "Rotate" => pivot + V.Transform(p - pivot, rot),
            "Scale" when plane != default => pivot + (p-pivot)*planeScale,
            "Scale" => p + (axis == default ? p - pivot : V.Dot(p - pivot, axis) * axis) * (MathF.Exp(Clamp(amount, -6, 6)) - 1),
            _ => p + shift
        };
        bool free = ui.ModellingMode || ui.tool == "Scale" || e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var joint = ui.tool == "Rotate" ? ui.joint : null;
        if (intervalPointer != null)
        {
            intervalFree = free;
            intervalChange = (point,center) => center + (Change(point-center+pivot)-pivot);
        }
        ui.model.Transform(moving, Change, free, joint,bindMacros:intervalPointer == null);
        if (free) ui.ClampEdit(ui.model,initial,targets:moving,direction:ui.tool == "Move" ? axis : default);
        else ui.ConstrainEdit(ui.model,initial,joint);
        ui.Draw();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        mouse = e.GetPosition(this);
        if (MovingPreview)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) { MovePreview(mouse); FinishPreviewMove(true); }
            e.Handled=true;
            return;
        }
        if (EditingTrail)
        {
            if (e.InitialPressMouseButton == MouseButton.Left) { UpdateTrailDrag(mouse); FinishTrail(true); }
            e.Handled = true;
            return;
        }
        ui.ReleaseHeld(e.Timestamp);
        var select = pendingSelection;
        pendingSelection = null;
        if (select != null && e.InitialPressMouseButton == MouseButton.Left && !recorded && ((Vector)(mouse - down)).Length < 3)
        {
            drag = boxing = false;
            e.Pointer.Capture(null);
            select();
            return;
        }
        if (right)
        {
            right = false; e.Pointer.Capture(null); e.Handled = true;
            if (!navigated && e.InitialPressMouseButton == MouseButton.Right)
            {
                var (m, x) = Hit(mouse);
                if (m != null && x != null && !ui.selected.Contains(x)) ui.Activate(m, m.Parts.First(p => p.Items.Contains(x)), x);
                ui.Actions(ui.model, ui.part, x, sceneMenu: true).Open(this);
            }
            return;
        }
        if (boxing)
        {
            boxing = false; e.Pointer.Capture(null);
            if (((Vector)(mouse - down)).Length > 3) BoxSelect();
            else if (!extendBox) ui.SelectGroup(ui.model, []);
            ui.RequestFrame(this); return;
        }
        if (e.InitialPressMouseButton == MouseButton.Middle && !drag) return;
        if (drag && Creating && ((Vector)(e.GetPosition(this) - down)).Length > 5)
        {
            mouse = e.GetPosition(this); Place(Hit(mouse).Item2, mouse); ui.Run("Select");
        }
        intervalPointer = null;
        if (recorded && intervalChange != null && intervalSnapshot != null)
        {
            ui.SaveIntervalUndo(intervalSnapshot);
            intervalSnapshot = null;
            ui.TransformInterval(moving,intervalChange,intervalFree);
        }
        else if (recorded && ui.ModellingMode)
        {
            drag = false;
            FinishModelDrag();
            e.Pointer.Capture(null);
            return;
        }
        else if (recorded)
            foreach (var p in ui.model.Parts.Where(p => p.Tracks.Any(n =>
                initial.TryGetValue(n,out var v) && n.Position != v ||
                initialRotations.TryGetValue(n,out var q) && n.Rotation != q))) ui.CommitPose(p);
        bool changed = recorded || Creating;
        drag = recorded = false; e.Pointer.Capture(null);
        (hover, hoverCenter, hoverPlane) = Handle(mouse);
        hoverBall = hoverCenter && ui.tool == "Rotate" && gizmo is Point origin && ((Vector)(mouse - origin)).Length <= BallRadius;
        if (changed) ui.Refresh(); else ui.Draw();
    }
    void FinishModelDrag()
    {
        recorded = false;
        bool valid = ui.CommitGeometry(ui.model,initial,geometrySnapshot!,ui.CaptureSelection());
        geometrySnapshot = null;
        ui.Refresh();
        if (!valid) ui.ShowInvalidLink();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (recorded && ui.ModellingMode) FinishModelDrag();
        FinishPreviewMove(false);
        CancelIntervalDrag(Key.Escape);
        FinishTrail(false);
        ui.ReleaseHeld();
        pendingSelection = null;
        right = boxing = drag = false;
    }
    void Place(Element? hit, Point p)
    {
        ui.part = ui.XmlTarget();
        var list = ui.part.Items; var chain = ui.chain; var names = ui.model.Index().Keys.ToHashSet();
        Element Add(string type, V pos = default, string? name = null)
        {
            var x = Element.Create(name != null && names.Add(name) ? name : Model.Unique(names, type + "-"), type, pos); list.Add(x); return x;
        }
        void Cap(Element edge)
        {
            var cap = Add("Capsule", default, "Capsule_" + edge.Name);
            ui.selected = [cap];
            cap["Edge"] = edge.Name; cap["Radius1"] = cap["Radius2"] = "4"; cap["Margin1"] = cap["Margin2"] = "0";
        }
        void Tri(Element a, Element b, Element c)
        {
            var t = Add("Triangle"); t["Node1"] = a.Name; t["Node2"] = b.Name; t["Node3"] = c.Name;
        }
        if (hit?.Type == "Edge") { Cap(hit); chain.Clear(); ui.Run("Select"); return; }
        var location = Placement(p);
        if (ui.scene.Ground) location.Y = Max(0,location.Y);
        var node = hit ?? Add("Node", location); ui.selected = [node];
        if (ui.tool == "Node" || chain.LastOrDefault() == node) return;
        if (ui.tool == "Triangle tool")
        {
            if (chain.Count >= 2)
            {
                var a = chain[^2];
                var b = chain[^1];
                if (node == a) return;
                var namesOfFace = new HashSet<string> { a.Name, b.Name, node.Name };
                if (ui.model.Items.Any(t => t.Type == "Triangle" &&
                    namesOfFace.SetEquals([t["Node1"], t["Node2"], t["Node3"]]))) return;
                Tri(a, b, node);
                ui.selected = [list[^1]];
                ui.Run("Select");
                return;
            }
            chain.Add(node); return;
        }
        if (chain.Count > 0)
        {
            var first = chain[^1]; string type = ui.tool == "Muscle" ? "Muscle" : "Edge";
            var edge = ui.model.Items.FirstOrDefault(x => x.Type == type &&
                (x["End1"] == first.Name && x["End2"] == node.Name || x["End1"] == node.Name && x["End2"] == first.Name));
            if (edge == null)
            {
                edge = Add(type); edge["End1"] = first.Name; edge["End2"] = node.Name;
                edge.Set("Length", V.Distance(first.Position, node.Position)); edge["Fixed"] = "0"; edge["Visible"] = "1"; edge["Collisible"] = type == "Edge" ? "1" : "0";
            }
            if (ui.tool == "Capsule tool") Cap(edge);
        }
        chain.Clear(); chain.Add(node);
    }
}
