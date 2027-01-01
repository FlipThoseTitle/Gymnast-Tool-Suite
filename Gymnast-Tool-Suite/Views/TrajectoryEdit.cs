namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal Dictionary<Element,V[]>? PreviewTrails;
    Dictionary<string,V>? trailPose;

    // Evaluate offsets against the original samples on every move. Changes
    // never accumulate between pointer events and cancelling needs no undo.
    internal V TrailOffset(TrailHandle h, int i, V drag, bool ballistic)
    {
        int a = h.First, b = h.Last, k = h.Index;
        if (a == b) return drag;
        float t = (float)(i-a)/(b-a);
        if (ballistic)
        {
            if (i == a || i == b) return default;
            var points = trails![h.Node];
            float seconds = (float)(b-a)/scene.Fps;
            return V.Lerp(points[a],points[b],t) + V.UnitY*(.5f*scene.Gravity*seconds*seconds*t*(1-t)) - points[i];
        }
        if (k == a) return drag*(1-t);
        if (k == b) return drag*t;
        // Two parabolic offsets meet with zero slope at the grabbed frame.
        // Their endpoints stay planted even with an off-centre grab.
        float u = (float)(i-k)/(i < k ? k-a : b-k);
        return drag*(1-u*u);
    }

    HashSet<string> TrailDrivers(TrailHandle h)
    {
        var nodes = TrailModel.Index();
        HashSet<string> moving = [h.Node.Name];
        Queue<Element> queue = new();
        queue.Enqueue(h.Node);
        if (h.Node.Type == "CenterOfMass")
            foreach (var node in nodes.Values.Where(n => n.Type == "Node" && n.F("Mass",1) > 0)) Add(node.Name);
        void Add(string name)
        {
            if (nodes.TryGetValue(name,out var n) && n.Point && n.F("Fixed")==0 && moving.Add(name))
                queue.Enqueue(n);
        }
        var edges = TrailModel.Items.Where(e => e.Type == "Edge").ToArray();
        while (queue.TryDequeue(out var parent))
        {
            if (parent.Type is "MacroNode" or "CenterOfMass")
                foreach (var (key,name) in parent.A)
                    if (key.StartsWith("ChildNode",StringComparison.Ordinal)) Add(name);
            if (h.Node.Type != "CenterOfMass") continue;
            foreach (var edge in edges)
            {
                if (edge["End1"] == parent.Name) Add(edge["End2"]);
                if (edge["End2"] == parent.Name) Add(edge["End1"]);
            }
        }
        return moving;
    }

    // Paths, preview and range protection start from the same displayed pose.
    Dictionary<string,V> TrailFrame(int frame)
    {
        var positions = TrailModel.Positions(frame);
        if (TrailModel.Parts.Any(p => p.Interpolating(frame))) SolvePose(TrailModel,positions,null);
        else BlockPose(TrailModel,positions);
        return positions;
    }

    readonly Dictionary<int,Dictionary<string,V>> originalTrail = [];
    Dictionary<string,V> ShiftFrame(TrailHandle h, int frame, HashSet<string> moving, V delta)
    {
        if (!originalTrail.TryGetValue(frame,out var before)) originalTrail[frame] = before = TrailFrame(frame);
        if (delta == default) return before;
        var positions = new Dictionary<string,V>(before);
        foreach (string name in moving) positions[name] += delta;
        if (!h.Node.IsBlock)
        {
            // A dragged joint drives the neighbouring links. A COM edit
            // translates the rig and lets the contact solver bend its limbs.
            Element? pin = h.Node.Type == "Node" ? h.Node : null;
            if (pin != null)
            {
                if (scene.Ground && Contacts(TrailModel).Contains(pin.Name))
                    positions[pin.Name] = positions[pin.Name] with { Y = Math.Max(Floor.Height(pin),positions[pin.Name].Y) };
                barriers.GetValueOrDefault(TrailModel)?.Resolve(positions,before,n => n == pin.Name);
            }
            SolvePose(TrailModel,positions,before,pin,editing:true);
            TrailModel.FollowChildren(positions);
        }
        else barriers.GetValueOrDefault(TrailModel)?.Resolve(positions,before,n => n == h.Node.Name);
        return positions;
    }

    readonly Dictionary<int,Dictionary<string,V>> stagedTrail = [];

    internal void PreviewTrail(TrailHandle h,V delta,bool gravity)
    {
        var source = Trails();
        PreviewTrails = source.ToDictionary(p => p.Key,p => (V[])p.Value.Clone());
        stagedTrail.Clear();
        var moving = TrailDrivers(h);
        int index = gravity ? (h.First+h.Last)/2 : h.Index;
        for (int i=h.First;i<=h.Last;i++)
        {
            int frame = TrailFrames[i];
            var shift = TrailOffset(h,i,delta,gravity);
            var pose = stagedTrail[frame] = ShiftFrame(h,frame,moving,shift);
            foreach (var (node,path) in PreviewTrails) path[i] = pose[node.Name];
            if (i == index) trailPose = pose;
        }
        UpdateFrame();
    }

    internal void EndTrail(TrailHandle h, bool commit)
    {
        PreviewTrails = null;
        trailPose = null;
        UpdateFrame();
        try
        {
            if (!commit || stagedTrail.Count == 0 || !TrailModel.Parts.Contains(h.Source)) return;
            var moving = TrailDrivers(h);
            StoreMotionRange(TrailModel.Parts.Where(p => p == h.Source || p.Tracks.Any(n => moving.Contains(n.Name))),
                stagedTrail,TrailFrame,record:true);
        }
        finally { stagedTrail.Clear(); originalTrail.Clear(); }
    }

    // Both timeline and trajectory edits stage all poses before touching any keys.
    void StoreMotionRange(IEnumerable<Part> layers, Dictionary<int,Dictionary<string,V>> staged,
        Func<int,Dictionary<string,V>> original, bool record, bool includeSamples = false)
    {
        var edits = new List<(Part Part,int Frame,Pose Pose)>();
        foreach (var part in layers.Where(p => p.Anchor == null && (p.Keys.Count > 0 || includeSamples && p.Samples.Count>0)))
        {
            var names = part.Tracks.Select(n => n.Name).ToArray();
            // Editing a key can also affect the neighbouring Bézier handles.
            // Protect the old evaluated samples beyond a partial selection.
            int start = includeSamples ? part.FirstFrame : part.Keys.Keys[0];
            int end = includeSamples ? part.LastFrame : part.Keys.Keys[^1];
            var frames = new SortedSet<int>(staged.Keys.Where(f => f >= start && f <= end));
            foreach (int f in frames.Where(part.Keys.ContainsKey).ToArray())
            {
                var old = part.Keys[f];
                if (names.All(n => old.Points.TryGetValue(n,out var p) && p == staged[f][n])) continue;
                int index = part.Keys.IndexOfKey(f);
                for (int j=Math.Max(0,index-2);j<=index+1 && j+1<part.Keys.Count;j++)
                {
                    var curve = part.Keys.Values[j].Curve;
                    if ((j < index-1 || j > index) && curve != Interpolation.Bezier) continue;
                    for (int t=part.Keys.Keys[j]+1;t<part.Keys.Keys[j+1];t++)
                        if (part.Stored(t) == null) frames.Add(t);
                }
            }
            foreach (int frame in frames)
            {
                bool guard = !staged.TryGetValue(frame,out var stage);
                var result = stage ?? original(frame);
                var old = part.Stored(frame);
                if (old != null && !old.CurveGuard && names.All(n => old.Points.TryGetValue(n,out var p) && p == result[n])) continue;
                var pose = new Pose
                {
                    CurveGuard = guard,
                    Curve = guard ? part.CurveAt(frame) :
                        old == null || old.CurveGuard ? Interpolation.Fixed : old.Curve,
                    Flag = part.ExportFlag(frame),
                    Rotation = old?.Rotation ?? (part.Primitive == null ? null : part.RotationAt(frame)),
                    RecoveredCurve = old?.RecoveredCurve ?? false,
                    Points = old == null ? [] : new(old.Points)
                };
                foreach (var name in names) pose.Points[name] = result[name];
                edits.Add((part,frame,pose));
            }
        }
        if (edits.Count == 0) return;
        if (record) Record();
        foreach (var (part,frame,pose) in edits)
            if (part.Keys.ContainsKey(frame)) part.Keys[frame] = pose;
            else part.Samples[frame] = pose;
        if (record) { Seek(scene.Frame); Refresh(); }
    }
}

internal partial class Viewport
{
    static readonly IBrush keyBlue = Brush.Parse("#164DB2");
    static readonly Pen outline = new(Brushes.White,1);
    static readonly Pen hollow = new(keyBlue,1.6);
    MainView.TrailHandle? trailGrab;
    V trailOrigin, trailDelta;
    bool fitGravity;
    IPointer? trailPointer;
    internal bool EditingTrail => trailGrab != null;
    bool CanEditTrail => Show("Trajectory Edit") && Show("Trajectory Path") &&
        ui.Mode == MainView.PhysicsMode.Off && !ui.MusclePreviewOpen && !ui.PickingPivot &&
        ui.ChildSelection == null && !ui.PickingSource && !Creating;

    // Give coincident takeoff, apex and landing handles separate hit targets.
    // On dense imported tracks keep the nearest playhead frame on top.
    IEnumerable<(MainView.TrailHandle Handle, Point At)> HandleLayout(Dictionary<Element,V[]> data)
    {
        if (!CanEditTrail || ui.TrailHandles.Count > 128)
        {
            foreach (var h in ui.TrailHandles) yield return (h,P(data[h.Node][h.Index]));
            yield break;
        }
        List<Point> placed = [];
        foreach (var h in ui.TrailHandles.OrderByDescending(h => h.Key)
            .ThenBy(h => Math.Abs(ui.TrailFrames[h.Index]-ui.scene.Frame)))
        {
            var origin = P(data[h.Node][h.Index]);
            var at = origin;
            for (int j=0;j<8 && placed.Any(p => ((Vector)(p-at)).Length < 10);j++)
            {
                double a = j*Math.PI/4;
                at = origin + new Point(Math.Sin(a)*15,-Math.Cos(a)*15);
            }
            placed.Add(at);
            yield return (h,at);
        }
    }

    MainView.TrailHandle? HitTrail(Point mouseAt)
    {
        var data = ui.Trails();
        MainView.TrailHandle? best = null;
        double distance = 9;
        foreach (var (h,at) in HandleLayout(data))
        {
            double d = ((Vector)(at-mouseAt)).Length;
            if (d > distance || d == distance && best != null &&
                Math.Abs(ui.TrailFrames[h.Index]-ui.scene.Frame) >= Math.Abs(ui.TrailFrames[best.Index]-ui.scene.Frame)) continue;
            best = h;
            distance = d;
        }
        return best;
    }

    bool BeginTrail(PointerPressedEventArgs e)
    {
        if (!CanEditTrail || HitTrail(down) is not { } h) return false;
        trailPointer = e.Pointer;
        trailGrab = h;
        trailOrigin = ui.Trails()[h.Node][h.Index];
        fitGravity = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        trailDelta = default;
        drag = true;
        e.Pointer.Capture(this);
        e.Handled = true;
        if (fitGravity) ui.PreviewTrail(h,default,true);
        return true;
    }

    void UpdateTrailDrag(Point at)
    {
        if (trailGrab is not { } h) return;
        double distance = ((Vector)(at-down)).Length;
        if (fitGravity)
        {
            if (distance >= 4) FinishTrail(false);
            return;
        }
        V next = distance < 2 ? default : World(at,trailOrigin)-World(down,trailOrigin);
        if (next == trailDelta) return;
        trailDelta = next;
        ui.PreviewTrail(h,trailDelta,false);
    }

    internal bool FinishTrail(bool commit)
    {
        if (trailGrab is not { } h) return false;
        trailGrab = null;
        drag = false;
        trailPointer?.Capture(null);
        trailPointer = null;
        ui.EndTrail(h,commit && (trailDelta != default || fitGravity && h.Last-h.First >= 2));
        return true;
    }
}

