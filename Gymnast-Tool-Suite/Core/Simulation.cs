using System.Threading;
using System.Numerics;
namespace Gymnast_Tool_Suite.Core;

internal static class Floor
{
    public static bool Enabled(Element n) => n.F("Collisible", 1) != 0;
    // A straight collidable edge stays above the plane exactly when both
    // endpoints do. A disabled edge adds no constraint of its own.
    public static HashSet<string> Contacts(IEnumerable<Element> items)
    {
        HashSet<string> contacts = [];
        foreach (var item in items)
        {
            if (item.Point && Enabled(item)) contacts.Add(item.Name);
            if (item.Type is "Edge" or "Muscle" && item.F("Collisible") != 0)
            {
                contacts.Add(item["End1"]); contacts.Add(item["End2"]);
            }
        }
        return contacts;
    }

    public static float Height(Element n)
    {
        if (!n.IsBlock) return 0;
        if (n.Rotation.IsIdentity) return n.F("SizeY")*.5f;
        float height = 0;
        for (int i=0;i<8;i++)
            height = Math.Max(height,-V.Transform(Blocks.Corner(i,Blocks.Size(n),Blocks.Rise(n)),n.Rotation).Y);
        return height;
    }
    public static V Limit(Element n, V p, HashSet<string> contacts)
    {
        if (contacts.Contains(n.Name)) p.Y = Math.Max(Height(n), p.Y);
        return p;
    }

    // Translate the whole imported pose, including any equipment. Clipping
    // individual joints here would change lengths and collapse the stance.
    public static void Lift(IEnumerable<Part> clips)
    {
        var sources = clips.Select(p =>
        {
            var contacts = Contacts(p.Items);
            return (p.Keys, nodes: p.Nodes.Where(n => contacts.Contains(n.Name)).ToArray());
        }).ToArray();
        foreach (int frame in sources[0].Keys.Keys)
        {
            float lowest = 0;
            foreach (var (keys, nodes) in sources)
                foreach (var n in nodes)
                    if (keys[frame].Points.TryGetValue(n.Name, out var p)) lowest = Math.Min(lowest, p.Y);
            if (lowest >= 0) continue;
            foreach (var (keys, _) in sources)
            {
                var pose = keys[frame].Points;
                foreach (string name in pose.Keys) pose[name] -= lowest * V.UnitY;
            }
        }
    }
}

// A simulation owns its history. Positions in the model and its keys remain authored data.
internal sealed class Simulation
{
    readonly Model model;
    readonly bool live;
    readonly Element[] nodes;
    readonly record struct Link(int A, int B, float Length, float ShareA, V RestDirection);
    readonly Link[] links;
    readonly int[] macroAnchors;
    readonly int pivot;
    readonly int[] helpers;
    BlockContacts? obstacles;
    readonly Dictionary<string,V> lastPose = [];
    public Func<Model,Dictionary<string,V>>? OtherPose;
    readonly HashSet<string> contacts;
    readonly V[] position, velocity, previous;
    readonly bool[] mobile, wasDynamic, wasDriven;
    readonly Part?[] clothLayer;
    readonly V[] lastKeyPosition, releaseVelocity;
    int lastFrame = -1;
    readonly HashSet<int> ragdollFrames;
    // A baked interval ends with a virtual step key for each simulated point.
    readonly Dictionary<string,V> carried = [];
    readonly Dictionary<int,(V Target, V Speed, double Time)> heldPoints = [];
    readonly Dictionary<string,int> ids;

    readonly Dictionary<int,LiveBlock> bodies = [];
    readonly Dictionary<Element,Part> blockLayers;
    int currentFrame;
    internal Func<Element,System.Numerics.Quaternion>? OtherRotation;
    internal System.Numerics.Quaternion Rotation(Element item) =>
        ids.TryGetValue(item.Name,out int id) && nodes[id] == item && bodies.TryGetValue(id,out var body)
            ? body.Rotation : blockLayers.TryGetValue(item,out var layer) ? layer.RotationAt(currentFrame) : item.Rotation;

    internal void ResetMotion(Dictionary<string,V> pose)
    {
        lastFrame = -1;
        lastPose.Clear();
        for (int i=0;i<nodes.Length;i++)
        {
            if (!bodies.ContainsKey(i))
            {
                previous[i] = position[i] = pose[nodes[i].Name];
                velocity[i] = releaseVelocity[i] = V.Zero;
                wasDriven[i] = wasDynamic[i] = false;
            }
            Display[nodes[i].Name] = position[i];
        }
    }

    public void Grab(string name, V target, double now)
    {
        if (!ids.TryGetValue(name, out int i)) return;
        if (bodies.TryGetValue(i,out var body)) { body.Grab(target); return; }
        if (nodes[i].IsBlock) return;
        V last = position[i];
        double elapsed = 1d/60;
        if (heldPoints.TryGetValue(i, out var previousGrab))
        {
            last = previousGrab.Target;
            elapsed = Math.Clamp((now-previousGrab.Time)/1000,1d/240,.1);
        }
        if (target == last && heldPoints.ContainsKey(i)) return;
        V speed = V.Clamp((target-last)/(float)elapsed,new V(-1800),new V(1800));
        heldPoints[i] = (target,speed,now);
    }

    public void Release(double now, bool ground)
    {
        foreach (var (i,grab) in heldPoints)
        {
            position[i] = ground ? Floor.Limit(nodes[i],grab.Target,contacts) : grab.Target;
            velocity[i] = grab.Speed * (float)Math.Clamp((500-(now-grab.Time))/400,0,1);
        }
        heldPoints.Clear();
        foreach (var body in bodies.Values) body.Release();
    }

    public readonly Dictionary<string,V> Display = [];

    public Simulation(Model model, bool live, bool bakeBlocks = false)
    {
        this.model = model;
        this.live = live;
        contacts = Floor.Contacts(model.Items);
        ragdollFrames = model.Parts.SelectMany(p => p.Ragdoll).ToHashSet();
        nodes = model.Items.Where(e => e.Point).ToArray();
        var cloth = model.Parts.SelectMany(layer => layer.Nodes
            .Where(n => n.Type == "Node" && n.F("Cloth") != 0).Select(n => (n,layer)))
            .ToDictionary(pair => pair.n,pair => pair.layer);
        clothLayer = nodes.Select(n => cloth.GetValueOrDefault(n)).ToArray();
        wasDriven = new bool[nodes.Length];
        lastKeyPosition = new V[nodes.Length];
        releaseVelocity = new V[nodes.Length];
        ids = nodes.Select((n,i) => (n.Name,i)).ToDictionary(x => x.Name,x => x.i);
        position = nodes.Select(n => n.Position).ToArray();
        blockLayers = model.Parts.Where(p => p.Primitive != null).ToDictionary(p => p.Primitive!);
        if (live || bakeBlocks)
            for (int i=0;i<nodes.Length;i++)
            {
                if (!nodes[i].IsBlock || nodes[i].F("Fixed",1)!=0) continue;
                var layer = blockLayers.GetValueOrDefault(nodes[i]);
                var start = bakeBlocks ? layer?.PhysicsStart : null;
                if (layer is { LastFrame: >= 0 } && start == null) continue;
                bodies.Add(i,new LiveBlock(nodes[i],start));
                position[i] = bodies[i].Origin;
            }
        pivot = ids.GetValueOrDefault("NPivot",-1);
        helpers = ids.Where(p => p.Key is "DetectorH" or "DetectorV" or "Camera" or "COM")
            .Select(p => p.Value).ToArray();
        // Vector's EdgesAll includes muscles, in XML order. Length is the
        // authored rest distance, independent of the pose at release.
        List<Link> constraints = [];
        foreach (var e in model.Items)
        {
            if (e.Type is not ("Edge" or "Muscle") || !ids.TryGetValue(e["End1"],out int a) ||
                !ids.TryGetValue(e["End2"],out int b) || a == b) continue;
            V delta = position[b] - position[a];
            float distance = delta.Length();
            float length = e.F("Length",distance);
            if (length < 0) continue;
            double ma = Math.Max(0,nodes[a].F("Mass",1)), mb = Math.Max(0,nodes[b].F("Mass",1));
            constraints.Add(new(a,b,length,ma+mb > 0 ? (float)(mb/(ma+mb)) : .5f,
                distance > 1e-6f ? delta/distance : V.UnitX));
        }
        links = constraints.ToArray();
        macroAnchors = links.SelectMany(link => new[] { link.A,link.B }).Distinct()
            .Where(i => nodes[i].Type == "MacroNode").ToArray();
        velocity = new V[nodes.Length]; previous = new V[nodes.Length];
        mobile = new bool[nodes.Length]; wasDynamic = new bool[nodes.Length];
    }

    public void Step(Dictionary<string,V> pose, int frame, float dt, SceneData scene, bool interpolated = false)
    {
        currentFrame = frame;
        obstacles ??= new BlockContacts(scene,model);
        bool ragdoll = ragdollFrames.Contains(frame);
        var sample = interpolated && !ragdoll && frame != lastFrame ? model.Positions(frame) : pose;
        // Live playback can start directly on the first marked frame, or
        // skip the preceding sample. Reconstruct only the incoming keys.
        bool entering = ragdoll && frame != lastFrame && frame > 0 && !ragdollFrames.Contains(frame-1);
        var incoming = live && entering && lastFrame != frame-1 ? model.Positions(frame-1) : null;
        var prior = incoming != null && frame > 1 && !ragdollFrames.Contains(frame-2)
            ? model.Positions(frame-2) : null;
        var missed = live && !ragdoll && frame > 0 && frame != lastFrame && frame != lastFrame+1 &&
            !ragdollFrames.Contains(frame-1) ? model.Positions(frame-1) : null;
        if (obstacles.Any)
            for (int i=0;i<nodes.Length;i++) lastPose[nodes[i].Name] = Display.GetValueOrDefault(nodes[i].Name,position[i]);
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            if (bodies.TryGetValue(i,out var body))
            {
                previous[i] = position[i];
                // Frame zero is the authored starting transform, before gravity.
                if (live || frame > 0) body.Step(dt,scene);
                position[i] = body.Origin;
                continue;
            }
            if (n.IsBlock)
            {
                // Fixed and keyed primitives are kinematic colliders.
                previous[i] = position[i];
                position[i] = pose[n.Name];
                continue;
            }
            V target = pose[n.Name];
            bool clothDriven = !ragdoll && clothLayer[i] is { } layer &&
                (carried.ContainsKey(n.Name) || layer.Drives(n.Name,frame));
            bool held = heldPoints.TryGetValue(i,out var handle) && !clothDriven;
            bool driven = !held && !ragdoll && n.Type == "Node" && (clothLayer[i] == null || clothDriven);
            bool active = n.Type == "Node" && n.F("Fixed") == 0 &&
                (ragdoll || clothLayer[i] != null && !driven);
            // Measure motion once per timeline frame, independent of solver substeps.
            if (active && !held && incoming != null && n.Type == "Node")
            {
                V start = incoming[n.Name], before = prior?[n.Name] ?? start;
                if (scene.Ground)
                {
                    start = Floor.Limit(n,start,contacts);
                    before = Floor.Limit(n,before,contacts);
                }
                position[i] = start;
                velocity[i] = (start-before)*scene.Fps;
                wasDynamic[i] = true;
            }
            else if (active && !held && wasDriven[i] && frame == lastFrame + 1)
            {
                position[i] = lastKeyPosition[i];
                velocity[i] = releaseVelocity[i];
                wasDynamic[i] = true;
            }
            if (driven && frame != lastFrame)
            {
                V key = sample[n.Name];
                if (scene.Ground) key = Floor.Limit(n,key,contacts);
                releaseVelocity[i] = wasDriven[i] && frame == lastFrame + 1
                    ? (key-lastKeyPosition[i])*scene.Fps : V.Zero;
                if (missed != null && (clothLayer[i]?.Drives(n.Name,frame-1) ?? true))
                {
                    V before = missed[n.Name];
                    if (scene.Ground) before = Floor.Limit(n,before,contacts);
                    releaseVelocity[i] = (key-before)*scene.Fps;
                }
                lastKeyPosition[i] = key;
            }
            wasDriven[i] = driven;
            mobile[i] = active && !held;
            if (held || !active || !wasDynamic[i])
            {
                var next = held ? handle.Target : target;
                if (scene.Ground) next = Floor.Limit(n,next,contacts);
                velocity[i] = V.Zero;
                previous[i] = position[i] = next;
            }
            else
            {
                previous[i] = position[i];
                float damping = !ragdoll && clothLayer[i] != null ? Math.Clamp(n.F("Attenuation"),0,1)
                    : 0;
                velocity[i] *= MathF.Pow(1-damping,dt*60);
                velocity[i].Y -= scene.Gravity*dt;
                position[i] += velocity[i]*dt;
            }
            wasDynamic[i] = active;
        }
        // Cloth links must follow the simulated skeleton, even when their
        // macro endpoint belongs to another animation layer.
        if (ragdoll && macroAnchors.Length > 0)
        {
            for (int i=0;i<nodes.Length;i++) Display[nodes[i].Name] = position[i];
            model.FollowChildren(Display);
            foreach (int i in macroAnchors) position[i] = Display[nodes[i].Name];
        }
        // ModelLine.Iterative projects both endpoints about the same mass
        // center once per tick. A pinned endpoint keeps its share unapplied.
        int passes = ragdoll ? 1 : 8;
        for (int pass = 0; pass < passes; pass++)
        {
            foreach (var (a,b,length,shareA,restDirection) in links)
            {
                bool moveA = mobile[a], moveB = mobile[b];
                if (!moveA && !moveB) continue;
                var delta = position[b]-position[a];
                float distance = delta.Length();
                var correction = distance > 1e-6f ? delta*((distance-length)/distance) : -restDirection*length;
                if (moveA) position[a] += correction * (ragdoll || moveB ? shareA : 1);
                if (moveB) position[b] -= correction * (ragdoll || moveA ? 1-shareA : 1);
            }
            if (obstacles.Any && (pass==0 || pass==passes-1))
            {
                for (int i=0;i<nodes.Length;i++) Display[nodes[i].Name] = position[i];
                bool Mobile(string name) => mobile[ids[name]] || (live || frame > 0) && bodies.ContainsKey(ids[name]) ||
                    heldPoints.ContainsKey(ids[name]) && !wasDriven[ids[name]];
                obstacles.Resolve(Display,lastPose,Mobile,OtherPose,rotation:OtherRotation ?? Rotation);
                foreach (var (id,block) in bodies)
                {
                    V corrected = Display[nodes[id].Name];
                    block.Correct(corrected,corrected-position[id]);
                    // Another body can push a resting primitive below the plane
                    // after integration. Clamp the rotated support point before caching.
                    if (scene.Ground && Floor.Enabled(nodes[id]) && (live || frame > 0))
                    {
                        block.KeepAboveGround();
                        Display[nodes[id].Name] = block.Origin;
                    }
                }
                for (int i=0;i<nodes.Length;i++) position[i] = Display[nodes[i].Name];
            }
            if (scene.Ground)
                for (int i = 0; i < nodes.Length; i++)
                    if (mobile[i]) position[i] = Floor.Limit(nodes[i],position[i],contacts);
        }
        if (ragdoll && pivot >= 0)
            foreach (int i in helpers)
                if (!heldPoints.ContainsKey(i) && nodes[i].F("Fixed") == 0)
                {
                    position[i] = position[pivot] + new V(-1,1,0);
                    if (scene.Ground) position[i] = Floor.Limit(nodes[i],position[i],contacts);
                    previous[i] = previous[pivot] + new V(-1,1,0);
                }
        for (int i = 0; i < nodes.Length; i++)
        {
            if (mobile[i])
            {
                // The first integration step starts at the incoming pose.
                velocity[i] = (position[i]-previous[i])/dt;
                if (scene.Ground && contacts.Contains(nodes[i].Name) && position[i].Y <= Floor.Height(nodes[i]))
                {
                    velocity[i].Y = 0;
                    velocity[i] *= .88f;
                }
            }
            Display[nodes[i].Name] = position[i];
        }
        if (nodes.Any(n => n.Type == "MacroNode")) model.FollowChildren(Display);
        if (obstacles.Any)
            obstacles.Resolve(Display,lastPose,name => !nodes[ids[name]].IsBlock,OtherPose,rotation:OtherRotation ?? Rotation);
        if (scene.Ground)
            foreach (var node in nodes)
                if (node.Type == "MacroNode") Display[node.Name] = Floor.Limit(node,Display[node.Name],contacts);
        lastFrame = frame;
    }

    internal sealed record Cache(string[] Names, V[][] Frames)
    {
        // Keep primitive transforms separate from the node tracks used by
        // ragdoll recovery, holds and binary animation export.
        internal readonly Dictionary<string,BlockTransform[]> Blocks = [];
        internal Quaternion Rotation(string name, int frame, float blend)
        {
            if (!Blocks.TryGetValue(name,out var track)) return Quaternion.Identity;
            int f = Math.Clamp(frame,0,track.Length-1);
            return blend > 0 && f+1 < track.Length
                ? Quaternion.Slerp(track[f].Rotation,track[f+1].Rotation,blend)
                : track[f].Rotation;
        }

        readonly Dictionary<string,System.Collections.BitArray> holds = [];
        public void Hold(string name, int frame)
        {
            if (!holds.TryGetValue(name,out var track))
                holds[name] = track = new(Frames.Length);
            track[frame] = true;
        }
        public bool IsHeld(string name, int frame) =>
            holds.TryGetValue(name,out var track) && frame < track.Length && track[frame];

        public void Read(int frame, Dictionary<string,V> output, float blend = 0)
        {
            foreach (var (name,track) in Blocks)
            {
                int f = Math.Clamp(frame,0,track.Length-1);
                output[name] = blend > 0 && f+1 < track.Length
                    ? V.Lerp(track[f].Position,track[f+1].Position,blend) : track[f].Position;
            }
            var points = Frames[Math.Min(frame,Frames.Length-1)];
            var next = blend > 0 && frame + 1 < Frames.Length ? Frames[frame+1] : points;
            for (int i=0;i<Names.Length;i++)
                output[Names[i]] = blend > 0 && !IsHeld(Names[i],frame) ? V.Lerp(points[i],next[i],blend) : points[i];
        }
    }
    sealed class BakeTrack
    {
        internal readonly Simulation sim;
        internal readonly Cache cache;
        internal Dictionary<string,V> pose = [];
        readonly Dictionary<string,Part> layers;
        RagdollPose? recovery;

        internal BakeTrack(SceneData scene, Model model, bool solid)
        {
            sim = new Simulation(model,false,bakeBlocks:true);
            var names = sim.nodes.Where(n => (n.Type == "Node" || n.Type == "CenterOfMass" &&
                n.Name == "COM" && sim.pivot >= 0) && n.F("Fixed") == 0 &&
                (solid || sim.ragdollFrames.Count > 0 || n.F("Cloth") != 0)).Select(n => n.Name).ToArray();
            cache = new Cache(names,solid || names.Length > 0 ? new V[scene.End+1][] : [Array.Empty<V>()]);
            foreach (int id in sim.bodies.Keys)
                cache.Blocks.Add(sim.nodes[id].Name,new BlockTransform[scene.End+1]);
            layers = model.Parts.SelectMany(p => p.Nodes.Select(n => (n.Name, Layer:p)))
                .ToDictionary(x => x.Name,x => x.Layer);
        }

        internal void Prepare(int f)
        {
            var model = sim.model;
            var names = cache.Names;
            var frames = cache.Frames;
            bool ragdoll = sim.ragdollFrames.Contains(f);
            if (ragdoll)
            {
                recovery = null;
                sim.carried.Clear();
            }
            else if (f > 0 && sim.ragdollFrames.Contains(f-1))
            {
                for (int i=0;i<names.Length;i++) sim.carried[names[i]] = frames[f-1][i];
                recovery = new(f-1,new(sim.carried));
            }
            pose = model.Positions(f,new(),recovery);
            if (sim.carried.Count > 0)
            {
                // A real key or an explicitly animated span takes back only its own track.
                foreach (var (name,value) in sim.carried)
                {
                    if (layers[name].Drives(name,f))
                    {
                        sim.carried.Remove(name);
                        continue;
                    }
                    pose[name] = value;
                    cache.Hold(name,f);
                }
                if (sim.carried.Count > 0) model.FollowChildren(pose);
            }
        }

        internal void Store(int f)
        {
            cache.Frames[f] = cache.Names.Select(n => sim.Display[n]).ToArray();
            foreach (var (id,body) in sim.bodies)
            {
                string name = sim.nodes[id].Name;
                // Apply previously baked keys after the final substep without
                // losing the momentum needed for the next unbaked frame.
                if (sim.blockLayers.TryGetValue(sim.nodes[id],out var layer) &&
                    layer.Stored(f) is { Rotation: { } rotation } key && key.Points.TryGetValue(name,out var point))
                {
                    if (sim.Display[name] != point || body.Rotation != rotation) body.Align(point,rotation);
                    sim.Display[name] = sim.position[id] = point;
                }
                cache.Blocks[name][f] = new(sim.Display[name],body.Rotation);
            }
        }
    }

    public static Cache Bake(SceneData scene, Model model, CancellationToken token) =>
        BakeAll(scene,token)[scene.Models.IndexOf(model)];

    // Advance all models on the same clock so a block on another XML/model
    // is seen at its simulated position and orientation during contacts.
    internal static Cache[] BakeAll(SceneData scene, CancellationToken token)
    {
        bool solid = scene.Models.Any(m => m.Items.Any(e => e.IsBlock));
        var tracks = scene.Models.Select(m => new BakeTrack(scene,m,solid)).ToArray();
        if (solid)
        {
            var models = tracks.ToDictionary(t => t.sim.model);
            var owners = tracks.SelectMany(t => t.sim.nodes.Where(n => n.IsBlock).Select(block => (block,t.sim)))
                .ToDictionary(x => x.block,x => x.sim);
            foreach (var track in tracks)
            {
                track.sim.OtherPose = m => models[m].sim.Display.Count > 0 ? models[m].sim.Display : models[m].pose;
                track.sim.OtherRotation = block => owners[block].Rotation(block);
            }
        }
        var active = tracks.Where(t => solid || t.cache.Names.Length != 0).ToArray();
        int steps = Math.Max(1,(int)Math.Ceiling(60d/scene.Fps));
        for (int f=0;active.Length>0 && f<=scene.End;f++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var t in active) t.Prepare(f);
            for (int i=0; i<(f==0 ? 1 : steps);i++)
                foreach (var t in active) t.sim.Step(t.pose,f,1f/(scene.Fps*steps),scene);
            foreach (var t in active) t.Store(f);
        }
        return tracks.Select(t => t.cache).ToArray();
    }
}
