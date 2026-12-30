using System.Threading;
using System.Threading.Tasks;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal enum PhysicsMode { Off, Live, Precomputed }
    internal PhysicsMode Mode { get; private set; }
    readonly Dictionary<Model,Simulation> simulations = [];
    readonly Dictionary<Model,Simulation.Cache> predictions = [];
    CancellationTokenSource? baking;
    double lastPhysics;
    bool syncingPhysics;

    void InitializePhysics()
    {
        void Tab(bool physics)
        {
            AttributeScroll.IsVisible = !physics;
            PhysicsScroll.IsVisible = physics;
            var outline = Brush.Parse("#999999");
            AttributeTab.BorderBrush = physics ? Brushes.Transparent : outline;
            PhysicsTab.BorderBrush = physics ? outline : Brushes.Transparent;
            AttributeTab.Background = physics ? Brushes.Transparent : Brushes.White;
            PhysicsTab.Background = physics ? Brushes.White : Brushes.Transparent;
        }
        Tab(false);
        AttributeTab.Click += (_,_) => Tab(false);
        PhysicsTab.Click += (_,_) => Tab(true);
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
            if (scene.Ground) foreach (var m in scene.Models) ClampEdit(m);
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
        PhysicsStatus.IsVisible = baked && baking != null;
        syncingPhysics = false;
    }

    internal void SetMode(PhysicsMode mode)
    {
        Stop(); Mode = mode;
        if (mode == PhysicsMode.Live && tool is not ("Select" or "Move")) { tool = "Select"; chain.Clear(); }
        ResetPhysics(); Draw();
    }

    void ResetPhysics()
    {
        baking?.Cancel(); baking = null;
        liveMotion.Clear(); contactCache.Clear(); barriers.Clear(); simulations.Clear(); predictions.Clear();
        if (scene.Models.Any(m => m.Items.Any(e => e.Type == "Cube")))
            foreach (var m in scene.Models) barriers[m] = new BlockContacts(scene,m);
        if (Mode == PhysicsMode.Live)
        {
            lastPhysics = clock.Elapsed.TotalMilliseconds;
            foreach (var m in scene.Models)
                simulations.Add(m,new Simulation(m,true) { OtherPose = other =>
                    simulations.TryGetValue(other,out var state) && state.Display.Count > 0 ? state.Display : other.Positions() });
            Schedule();
        }
        if (Mode == PhysicsMode.Precomputed) Precompute();
        SyncPhysics();
    }

    async void Precompute()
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
                return data.Models.Select(m => Simulation.Bake(data,m,job.Token)).ToArray();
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
            await Dialog("Physics preview",ex.Message);
        }
    }

    void Simulate(double now)
    {
        int steps = Math.Clamp((int)Math.Round((now-lastPhysics)/Period),0,6);
        if (steps == 0) return;
        lastPhysics = Math.Max(now-Period,lastPhysics+steps*Period);
        foreach (var (m,sim) in simulations)
        {
            var pose = sampled.TryGetValue(m,out var animated) ? animated : m.Positions();
            // Sample the whole update, including all solver substeps.
            if (show.Contains("Angular Momentum") && sim.Display.Count > 0)
                liveMotion[m] = (new(sim.Display), 60f / steps);
            else liveMotion.Remove(m);
            for (int i=0;i<steps;i++) sim.Step(pose,scene.Frame,1f/60,scene,previewBlend > 0);
        }
        UpdateFrame();
    }

    internal void Hold(Model m, Element n, V position, ulong timestamp)
    {
        if (simulations.TryGetValue(m,out var sim)) sim.Grab(n.Name,position,timestamp);
    }
    internal void ReleaseHeld(ulong timestamp = ulong.MaxValue)
    {
        foreach (var sim in simulations.Values) sim.Release(timestamp,scene.Ground);
    }

    internal void SetRagdoll(bool enabled)
    {
        if (interval.Count == 0) return;
        Record();
        if (enabled) part.Ragdoll.UnionWith(interval);
        else part.Ragdoll.ExceptWith(interval);
        Refresh();
    }

    readonly Dictionary<Model,HashSet<string>> contactCache = [];
    HashSet<string> Contacts(Model m) => contactCache.TryGetValue(m,out var set)
        ? set : contactCache[m] = Floor.Contacts(m.Items);

    readonly Dictionary<Model,BlockContacts> barriers = [];
    internal void ClampEdit(Model m, Dictionary<Element,V>? initial = null, Element? edited = null)
    {
        if (barriers.TryGetValue(m,out var world))
        {
            var pose = m.Positions();
            var start = initial?.ToDictionary(p => p.Key.Name,p => p.Value);
            bool Moving(string name) => edited?.Name == name || start != null && start.TryGetValue(name,out var p) && pose[name] != p;
            world.Resolve(pose,start,initial == null && edited == null ? null : Moving);
            foreach (var n in m.Items.Where(e => e.Point))
                if (n.Position != pose[n.Name]) n.Position = pose[n.Name];
        }
        if (!scene.Ground) return;
        var contacts = Contacts(m);
        foreach (var n in m.Items)
            if (n.Point && contacts.Contains(n.Name) && n.Position.Y < Floor.Height(n))
                n.Set("Y", Floor.Height(n));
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
        world.Resolve(pose,before,name => index[name].Type != "Cube");
    }

    internal Dictionary<string,V> DisplayPose(Model m)
    {
        if (simulations.TryGetValue(m,out var sim) && sim.Display.Count != 0) return sim.Display;
        var pose = sampled.TryGetValue(m,out var values) ? values : m.Positions();
        if (predictions.TryGetValue(m,out var cache))
        {
            pose = new(pose);
            cache.Read(scene.Frame,pose,previewBlend);
            if (previewBlend > 0 && !m.Parts.Any(layer => layer.Ragdoll.Contains(scene.Frame)))
                foreach (var layer in m.Parts.Where(p => p.HoldPreview(scene.Frame)))
                    foreach (var n in layer.Nodes.Where(n => n.Type == "Node" && (n.F("Cloth") == 0 || layer.Drives(n.Name,scene.Frame))))
                        pose[n.Name] = n.Position;
            m.FollowChildren(pose);
        }
        BlockPose(m,pose);
        if (scene.Ground)
            foreach (var n in m.Items)
                if (n.Point && Contacts(m).Contains(n.Name) && pose[n.Name].Y < Floor.Height(n))
                    pose[n.Name] = Floor.Limit(n,pose[n.Name],Contacts(m));
        return pose;
    }
}
