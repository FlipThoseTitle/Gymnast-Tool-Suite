using System.Threading;
using System.Threading.Tasks;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal enum PhysicsMode { Off, Live, Precomputed }
    internal PhysicsMode Mode { get; private set; }
    readonly Dictionary<Model,Simulation> simulations = [];
    readonly Dictionary<Element,Simulation> primitiveOwners = [];
    readonly Dictionary<Model,Simulation.Cache> predictions = [];
    CancellationTokenSource? baking;
    Task? calculation;
    double lastPhysics;
    long lastPlaybackTick;
    bool syncingPhysics;

    void InitializePhysics()
    {
        void Tab(Button active)
        {
            AttributeScroll.IsVisible = active == AttributeTab;
            PhysicsScroll.IsVisible = active == PhysicsTab;
            TweenScroll.IsVisible = active == TweenTab;
            foreach (var tab in new[] { AttributeTab, PhysicsTab, TweenTab })
            {
                tab.BorderBrush = tab == active ? Brush.Parse("#999999") : Brushes.Transparent;
                tab.Background = tab == active ? Brushes.White : Brushes.Transparent;
            }
            ResetTween();
        }
        InitializeTween();
        Tab(AttributeTab);
        AttributeTab.Click += (_,_) => Tab(AttributeTab);
        PhysicsTab.Click += (_,_) => Tab(PhysicsTab);
        TweenTab.Click += (_,_) => Tab(TweenTab);
        LiveButton.Click += (_,_) => SetMode(Mode == PhysicsMode.Live ? PhysicsMode.Off : PhysicsMode.Live);
        BakeButton.Click += (_,_) => SetMode(Mode == PhysicsMode.Precomputed ? PhysicsMode.Off : PhysicsMode.Precomputed);
        GravityField.KeyDown += (_,e) =>
        {
            if (e.Key == Key.Escape) GravityField.Text = scene.Gravity.ToString(CultureInfo.InvariantCulture);
            if (e.Key is Key.Enter or Key.Escape) cameras[0].Focus();
        };
        GravityField.LostFocus += (_,_) =>
        {
            if (Arithmetic.TryRead(GravityField.Text, out var g) && g >= 0 && float.IsFinite((float)g) && (float)g != scene.Gravity)
            {
                Record(); scene.Gravity = (float)g; Refresh();
            }
            SyncPhysics();
        };
        SmoothOption.IsCheckedChanged += (_,_) =>
        {
            if (syncingPhysics) return;
            Record(); scene.Smooth = SmoothOption.IsChecked == true; Draw();
        };
        GroundOption.IsCheckedChanged += (_,_) =>
        {
            if (syncingPhysics) return;
            Record(); scene.Ground = GroundOption.IsChecked == true;
            Refresh();
        };
        SyncPhysics();
    }

    void SyncPhysics()
    {
        syncingPhysics = true;
        GravityField.Text = scene.Gravity.ToString(CultureInfo.InvariantCulture);
        SmoothOption.IsChecked = scene.Smooth; GroundOption.IsChecked = scene.Ground;
        bool live = Mode == PhysicsMode.Live, baked = Mode == PhysicsMode.Precomputed;
        LiveButton.Background = live ? Brush.Parse("#D5E8FF") : Brush.Parse("#F2F3F5");
        BakeButton.Background = baked ? Brush.Parse("#D5E8FF") : Brush.Parse("#F2F3F5");
        Hints.Set(LiveButton, live ? "Turn Off Real-Time Physics" : "Turn On Real-Time Physics",
            live ? "Stop the live simulation and return to your edited poses." : "See motion as you drag objects. This preview does not create keyframes.");
        Hints.Set(BakeButton, baked ? "Turn Off Calculated Physics" : "Turn on Calculated Physics",
            baked ? "Before turning this off, select the frames you want to keep. Right-click the timeline and choose Bake Ragdoll to Keyframes."
                : "Calculate motion so you can revisit any frame. Bin and Bytes exports include calculated node motion through the last keyframe or ragdoll frame, whichever comes later.");
        PhysicsStatus.IsVisible = baked && baking != null;
        syncingPhysics = false;
    }

    internal void SetMode(PhysicsMode mode)
    {
        Stop(); Mode = mode;
        if (mode == PhysicsMode.Live && tool is not ("Select" or "Move")) { tool = "Select"; chain.Clear(); }
        ResetPhysics(keepAuto:true); Draw();
    }

    void ResetPhysics(bool keepAuto = false)
    {
        if (!keepAuto) InvalidateAuto();
        baking?.Cancel(); baking = null;
        liveMotion.Clear(); contactCache.Clear(); barriers.Clear(); simulations.Clear(); primitiveOwners.Clear(); predictions.Clear();
        if (scene.Models.Any(m => m.Items.Any(e => e.IsBlock)))
            foreach (var m in scene.Models) barriers[m] = new BlockContacts(scene,m);
        if (Mode == PhysicsMode.Live)
        {
            lastPhysics = clock.Elapsed.TotalMilliseconds;
            foreach (var m in scene.Models)
                simulations.Add(m,new Simulation(m,true) { OtherRotation = LiveRotation, OtherPose = other =>
                    simulations.TryGetValue(other,out var state) && state.Display.Count > 0 ? state.Display : other.Positions() });
            foreach (var (m,sim) in simulations)
                foreach (var item in m.Items)
                    if (item.IsBlock) primitiveOwners[item]=sim;
            Schedule();
        }
        calculation = Mode == PhysicsMode.Precomputed ? Precompute() : null;
        SyncPhysics();
    }

    async Task Precompute()
    {
        var original = scene.Models.ToArray();
        var snapshot = scene.Save();
        using var job = new CancellationTokenSource();
        baking = job;
        try
        {
            var results = await Task.Run(() =>
            {
                var data = SceneData.Read(snapshot);
                return Simulation.BakeAll(data,job.Token);
            }, job.Token);
            if (job.IsCancellationRequested) return;
            for (int i=0;i<original.Length;i++) predictions[original[i]] = results[i];
            baking = null; SyncPhysics(); Draw();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (job.IsCancellationRequested) return;
            baking = null; SetMode(PhysicsMode.Off);
            await Dialog("Physics Preview",ex.Message);
        }
    }

    void Simulate(double now)
    {
        const double tick = 1000d / Simulation.TickRate;
        int steps = Math.Clamp((int)Math.Floor((now-lastPhysics)/tick + 1e-9),0,6);
        long playbackTick = Playing ? (long)Math.Floor((now-started)*playbackSpeed/tick+1e-9) : 0;
        if (Playing) steps=(int)Math.Clamp(playbackTick-lastPlaybackTick,0,6);
        if (steps == 0) return;
        lastPlaybackTick=playbackTick;
        lastPhysics = Playing ? now : Math.Max(now-tick,lastPhysics+steps*tick);
        foreach (var (m,sim) in simulations)
        {
            if (show.Contains("Angular Momentum") && sim.Display.Count>0)
                liveMotion[m] = (new(sim.Display),(float)Simulation.TickRate/steps);
            else liveMotion.Remove(m);
        }
        if (Playing)
        {
            // All layers see the same tick, even if the window missed a redraw.
            if (playbackTick==steps)
                foreach (var sim in simulations.Values)
                    sim.TimelineStep(sim.PrepareFrame(firstFrame),firstFrame,0,scene,false);
            for (long i=playbackTick-steps+1;i<=playbackTick;i++)
            {
                long units=((long)firstFrame*Simulation.TickRate+i*scene.Fps)%
                    ((scene.End+1L)*Simulation.TickRate);
                int frame=(int)Math.Min(scene.End,(units+Simulation.TickRate-1)/Simulation.TickRate);
                int step=(int)(units/scene.Fps);
                foreach (var sim in simulations.Values)
                    sim.TimelineStep(sim.PrepareFrame(frame),frame,step,scene,phase:(int)(units%scene.Fps));
            }
            foreach (var (m,sim) in simulations)
                if (sampled.TryGetValue(m,out var pose)) sim.ShowAnimated(pose);
        }
        else
        {
            const float dt=1f/Simulation.TickRate;
            for (int i=0;i<steps;i++)
                foreach (var (m,sim) in simulations)
                {
                    var pose=sampled.TryGetValue(m,out var animated) ? animated : m.Positions();
                    if (sim.Display.Count==0) sim.Step(pose,scene.Frame,dt,scene,advance:false);
                    sim.Step(pose,scene.Frame,dt,scene);
                }
        }
        UpdateFrame();
    }

    internal System.Numerics.Quaternion BlockRotation(Model owner, Element block)
    {
        if (predictions.TryGetValue(owner,out var cache) && cache.Blocks.ContainsKey(block.Name))
            return cache.Rotation(block.Name,scene.Frame,previewBlend);
        if (simulations.TryGetValue(owner,out var sim)) return sim.Rotation(block);
        if (previewBlend > 0 && owner.Parts.FirstOrDefault(p => p.Primitive == block) is { } layer &&
            layer.LastFrame >= 0 && !layer.HoldPreview(scene.Frame))
            return System.Numerics.Quaternion.Slerp(layer.RotationAt(scene.Frame),layer.RotationAt(scene.Frame+1),previewBlend);
        return block.Rotation;
    }

    System.Numerics.Quaternion LiveRotation(Element block) =>
        primitiveOwners.TryGetValue(block,out var sim) ? sim.Rotation(block) : block.Rotation;

    internal void Hold(Model m, Element n, V position, ulong timestamp)
    {
        if (simulations.TryGetValue(m,out var sim)) sim.Grab(n.Name,position,timestamp);
    }
    internal void ReleaseHeld(ulong timestamp = ulong.MaxValue)
    {
        foreach (var sim in simulations.Values) sim.Release(timestamp,scene.Ground);
    }

    readonly Dictionary<Model,HashSet<string>> contactCache = [];
    HashSet<string> Contacts(Model m) => contactCache.TryGetValue(m,out var set)
        ? set : contactCache[m] = Floor.Contacts(m.Items);

    readonly Dictionary<Model,BlockContacts> barriers = [];
    internal void ConstrainEdit(Model m, Dictionary<Element,V> initial, Element? pivot = null)
    {
        if (ModellingMode || initial.Any(pair => pair.Key.IsBlock && pair.Key.Position != pair.Value) ||
            !initial.Any(pair => !pair.Key.IsBlock && pair.Key.Position != pair.Value))
        {
            ClampEdit(m,initial);
            return;
        }
        var pose = m.Positions();
        var before = initial.ToDictionary(pair => pair.Key.Name,pair => pair.Value);
        SolvePose(m,pose,before,pivot,editing:true);
        foreach (var node in initial.Keys)
            if (node.Position != pose[node.Name]) node.Position = pose[node.Name];
    }

    void SolvePose(Model m, Dictionary<string,V> pose, Dictionary<string,V>? before, Element? pivot = null, bool editing = false) =>
        PoseConstraints.Solve(m,pose,before,scene.Ground ? Contacts(m) : null,barriers.GetValueOrDefault(m),pivot,editing);

    internal void ClampEdit(Model m, Dictionary<Element,V>? initial = null, Element? edited = null,
        HashSet<Element>? targets = null, V direction = default)
    {
        if (ModellingMode && initial != null)
        {
            ClampGeometry(m,initial,edited,targets,direction);
            return;
        }
        if (barriers.TryGetValue(m,out var world))
        {
            var pose = m.Positions();
            var start = initial?.ToDictionary(p => p.Key.Name,p => p.Value);
            bool Moving(string name) => edited?.Name == name || start != null && start.TryGetValue(name,out var p) && pose[name] != p;
            world.Resolve(pose,start,initial == null && edited == null ? null : Moving);
            foreach (var n in m.Items.Where(e => e.Point))
                if (n.Position != pose[n.Name]) n.Position = pose[n.Name];
        }
        if (!scene.Ground || initial==null && edited==null) return;
        var contacts = Contacts(m);
        foreach (var n in m.Items)
            if (n.Point && (n==edited || initial!=null && initial.TryGetValue(n,out var old) && old!=n.Position)
                && contacts.Contains(n.Name) && n.Position.Y < Floor.Height(n))
                n.Set("Y", Floor.Height(n));
    }

    // Resolve the entire edited shape together. Clamping each vertex
    // independently would flatten a sloped edge or triangle on contact.
    void ClampGeometry(Model m, Dictionary<Element,V> initial, Element? edited, HashSet<Element>? targets, V direction)
    {
        var group = initial.Where(pair => pair.Key == edited || pair.Key.Position != pair.Value ||
            targets?.Contains(pair.Key) == true && (pair.Key.IsBlock || tool is "Rotate" or "Scale"))
            .Select(pair => pair.Key).ToArray();
        if (group.Length == 0) return;
        var mobile = group.Select(n => n.Name).ToHashSet();
        var pose = m.Positions();
        void Ground()
        {
            if (!scene.Ground) return;
            float lift = 0;
            var contacts = Contacts(m);
            foreach (var n in group)
                if (contacts.Contains(n.Name) && n.Type != "CenterOfMass")
                    lift = Math.Max(lift,Floor.Height(n)-pose[n.Name].Y);
            // The lower sphere of a tapered capsule can reach the floor
            // before either endpoint of its supporting edge.
            var index = m.Index();
            foreach (var cap in m.Items.Where(n => n.Type == "Capsule" && Floor.Enabled(n)))
            {
                if (!index.TryGetValue(cap["Edge"],out var edge) || !Floor.Enabled(edge)) continue;
                var a = edge["End1"];
                var b = edge["End2"];
                bool moveA = mobile.Contains(a), moveB = mobile.Contains(b);
                if (!moveA && !moveB) continue;
                // A trimmed end travels only a fraction of the displacement
                // when just one of the supporting vertices can move.
                void Limit(float t,float radius)
                {
                    float weight = (moveA ? 1-t : 0) + (moveB ? t : 0);
                    if (weight > .00001f)
                        lift = Math.Max(lift,(radius-V.Lerp(pose[a],pose[b],t).Y)/weight);
                }
                float r = cap.F("Radius1",3);
                Limit(cap.F("Margin1"),r);
                Limit(1-cap.F("Margin2"),cap.F("Radius2",r));
            }
            if (lift > 0)
                foreach (var name in mobile) pose[name] += V.UnitY*lift;
        }
        Ground();
        if (barriers.TryGetValue(m,out var world))
        {
            var start = initial.ToDictionary(p => p.Key.Name,p => p.Value);
            int? axis = direction == V.UnitX ? 0 : direction == V.UnitY ? 1 : direction == V.UnitZ ? 2 : null;
            world.Resolve(pose,start,mobile.Contains,translationAxis:axis,rigidGroup:true);
            Ground();
        }
        foreach (var n in group)
            if (n.Position != pose[n.Name]) n.Position = pose[n.Name];
        m.Apply();
    }

    internal void PlaceBlock(Model owner,Element cube)
    {
        var pose = owner.Positions();
        new BlockContacts(scene,owner).Resolve(pose,null,name => name == cube.Name);
        cube.Position = pose[cube.Name];
    }

    void BlockPose(Model m, Dictionary<string,V> pose, Dictionary<string,V>? before = null)
    {
        if (!barriers.TryGetValue(m,out var world)) return;
        var index = RenderIndex(m);
        world.Resolve(pose,before,name => !index[name].IsBlock && index[name].F("Fixed") == 0 &&
            (Mode != PhysicsMode.Off || index[name].F("Cloth") == 0));
        m.UpdateCenters(pose);
    }

    internal async Task ExportAnimation(string path)
    {
        var owner = model;
        var source = part;
        if (Mode != PhysicsMode.Precomputed)
        {
            Formats.Atomic(path, p => Formats.Export(owner, source, p,pose => SolvePose(owner,pose,null)));
            return;
        }

        // Never silently fall back to authored keys while the preview is baking.
        var pending = calculation ?? throw new InvalidOperationException("Physics calculation is unavailable.");
        await pending;
        if (pending != calculation || !predictions.TryGetValue(owner, out var cache))
            throw new InvalidOperationException("Physics changed during export. Retry after calculation finishes.");

        int last = source.Ragdoll.Where(f => f <= scene.End).DefaultIfEmpty(-1).Max();
        last = Math.Max(last, source.LastFrame);
        if (last < 0 && source.Nodes.Any(n => n.F("Cloth") != 0)) last = scene.End;
        if (source.Layer && source.Primitive is {} block && cache.Blocks.ContainsKey(block.Name))
            last=scene.End;
        Formats.Atomic(path, p => Formats.WriteAnimation(source,p,last + 1,frame => BakedPose(owner,cache,frame),
            frame => source.Primitive is {} item && cache.Blocks.ContainsKey(item.Name)
                ? cache.Rotation(item.Name,frame,0) : source.RotationAt(frame)));
    }

    Dictionary<string,V> BakedPose(Model owner, Simulation.Cache cache, int frame)
    {
        var pose = owner.Positions(frame);
        return ResolvePose(owner,pose,cache,frame,0);
    }

    internal Dictionary<string,V> DisplayPose(Model m)
    {
        if (tweenPreview != null && m == model) return tweenPreview;
        if (trailPose != null && m == TrailModel) return trailPose;
        if (MusclePreviewOpen || ModellingMode) return m.Positions();
        if (simulations.TryGetValue(m,out var sim) && sim.Display.Count != 0) return sim.Display;
        var pose = sampled.TryGetValue(m,out var values) ? values : m.Positions();
        var cache = predictions.GetValueOrDefault(m);
        return ResolvePose(m, cache == null ? pose : new(pose), cache, scene.Frame, previewBlend);
    }

    // Binary export uses the same integer-frame positions as the viewport.
    Dictionary<string,V> ResolvePose(Model m, Dictionary<string,V> pose, Simulation.Cache? cache, int frame, float blend)
    {
        if (cache != null)
        {
            cache.Read(frame,pose,blend);
            if (blend > 0)
                foreach (var layer in m.Parts.Where(p => !p.Ragdoll.Contains(frame) && p.HoldPreview(frame)))
                    foreach (var n in layer.Nodes.Where(n => n.Type == "Node" && (n.F("Cloth") == 0 || layer.Drives(n.Name,frame))))
                        if (!cache.IsHeld(n.Name,frame)) pose[n.Name] = n.Position;
            m.FollowChildren(pose);
        }
        // The bake already resolved contacts using oriented shapes across all
        // models. Reapplying the static boxes here would move the cached pose.
        else BlockPose(m,pose);
        return pose;
    }
}
