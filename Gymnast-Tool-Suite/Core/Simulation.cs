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

    // Infinite horizontal platform. Vector removes 20% of penetration
    // from tangential travel. Apply it in XZ, retaining the true impact point.
    internal static void Contact(ref V point, ref V previous)
    {
        if (point.Y >= 0) return;
        float depth = -point.Y;
        if (previous.Y > 0) previous = V.Lerp(previous,point,previous.Y/(previous.Y+depth));
        previous.Y = point.Y = 0;
        V slip = point-previous;
        float distance = slip.Length();
        float friction = depth*.2f;
        point = distance <= friction ? previous : point-slip*(friction/distance);
    }

    // A finite platform can have any orientation. Resolve the swept impact
    // in its tangent plane using the same friction as horizontal ground.
    internal static V Platform(V point, ref V previous, V push)
    {
        float depth = push.Length();
        if (depth < 1e-7f) return point;
        V normal=push/depth;
        float start=V.Dot(previous-point,normal);
        if (start>0) previous=V.Lerp(previous,point-push,start/(start+depth));
        else previous-=normal*start;
        V slip=point-previous;
        float distance=slip.Length();
        return distance<=.2f*depth ? previous : point-slip*(.2f*depth/distance);
    }

    // Lift an entire imported pose without changing link lengths.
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
    internal readonly record struct Link(int A, int B, float Length, float ShareA, V RestDirection)
    {
        internal void Solve(V[] points, bool moveA = true, bool moveB = true)
        {
            var delta = points[B]-points[A];
            float distance = delta.Length();
            var correction = distance > 1e-6f ? delta*((distance-Length)/distance) : -RestDirection*Length;
            if (moveA) points[A] += correction * ShareA;
            if (moveB) points[B] -= correction * (1-ShareA);
        }
    }
    internal const int TickRate = 60;
    readonly Link[] links, clothLinks;
    readonly record struct Macro(int Id, (int Child, float Weight)[] Terms);
    readonly Macro[] macros;
    readonly bool hasMacroLinks;
    readonly int pivot;
    readonly int[] helpers;
    BlockContacts? obstacles;
    readonly bool needsContacts;
    readonly Dictionary<string,V> lastPose = [];
    public Func<Model,Dictionary<string,V>>? OtherPose;
    readonly HashSet<string> contacts;
    readonly V[] position, velocity, previous;
    readonly bool[] mobile, wasDynamic, wasDriven;
    readonly Part?[] clothLayer;
    readonly V[] lastKeyPosition, releaseVelocity;
    int lastFrame = -1;
    readonly Part[] ragdollLayers;
    // A baked interval ends with a virtual step key for each simulated point.
    readonly Dictionary<string,V> carried = [];
    readonly Dictionary<string,Part> layers;
    readonly Dictionary<string,V> timelinePose = [];
    int preparedFrame = -1;
    readonly Dictionary<Part,RagdollPose> recovery = [];
    readonly Dictionary<int,(V Target, V Speed, double Time)> heldPoints = [];
    readonly Dictionary<string,int> ids;

    readonly Dictionary<int,LiveBlock> bodies = [];
    readonly Dictionary<Element,Part> blockLayers;
    // A loose primitive without an interval retains its continuous simulation.
    bool SimulateBlock(int id, int frame) => !blockLayers.TryGetValue(nodes[id],out var layer) ||
        layer.Ragdoll.Count == 0 || layer.Ragdoll.Contains(frame);
    int currentFrame;
    internal Func<Element,System.Numerics.Quaternion>? OtherRotation;
    internal System.Numerics.Quaternion Rotation(Element item) =>
        ids.TryGetValue(item.Name,out int id) && nodes[id] == item && bodies.TryGetValue(id,out var body)
            ? body.Rotation : blockLayers.TryGetValue(item,out var layer) ? layer.RotationAt(currentFrame) : item.Rotation;

    bool continuingCloth;

    internal void ResetMotion(Dictionary<string,V> pose, int? scrubFrame = null)
    {
        continuingCloth = false;
        lastFrame = -1;
        anchorFrame = preparedFrame = -1;
        recovery.Clear();
        carried.Clear();
        lastPose.Clear();
        for (int i=0;i<nodes.Length;i++)
        {
            // A scrub moves the anchors. Keep the live particle and its motion
            // history unless the destination pose explicitly controls it.
            if (scrubFrame is int frame && wasDynamic[i] && clothLayer[i] is { } layer &&
                nodes[i].F("Fixed") == 0 && (layer.Ragdoll.Contains(frame) || !layer.Drives(nodes[i].Name,frame)))
                continuingCloth = true;
            else if (bodies.TryGetValue(i,out var body))
            {
                if (blockLayers.TryGetValue(nodes[i],out var source) && source.Ragdoll.Count > 0)
                {
                    previous[i] = position[i] = pose[nodes[i].Name];
                    body.Align(position[i],source.RotationAt(scrubFrame ?? 0),clearMotion:true);
                }
            }
            else
            {
                previous[i] = position[i] = pose[nodes[i].Name];
                velocity[i] = releaseVelocity[i] = V.Zero;
                wasDriven[i] = wasDynamic[i] = false;
            }
        }
        if (continuingCloth) UpdateMacros();
        for (int i=0;i<nodes.Length;i++)
        {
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
        ragdollLayers = model.Parts.Where(p => p.Ragdoll.Count > 0 && p.Nodes.Any()).ToArray();
        nodes = model.Items.Where(e => e.Point).ToArray();
        layers = model.Parts.SelectMany(p => p.Nodes.Select(n => (n.Name, Layer:p)))
            .ToDictionary(x => x.Name,x => x.Layer);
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
                if (layer is { LastFrame: >= 0, Ragdoll.Count: 0 } && start == null) continue;
                bodies.Add(i,new LiveBlock(nodes[i],start));
                position[i] = bodies[i].Origin;
            }
        needsContacts = bodies.Count!=0 || nodes.Any(n=>!n.IsBlock);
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
        clothLinks = links.Where(l => clothLayer[l.A] != null || clothLayer[l.B] != null).ToArray();
        hasMacroLinks = links.Any(l => nodes[l.A].Type == "MacroNode" || nodes[l.B].Type == "MacroNode");
        macros = CompileMacros();
        velocity = new V[nodes.Length]; previous = new V[nodes.Length];
        mobile = new bool[nodes.Length]; wasDynamic = new bool[nodes.Length];
    }

    // The topology stays fixed until the editor rebuilds the simulation.
    // Resolve names and nested macro order once instead of rebuilding maps every tick.
    Macro[] CompileMacros()
    {
        List<Macro> result = [];
        HashSet<int> visiting = [], done = [];
        foreach (var layer in model.Parts)
            if (layer.LastFrame >= 0)
                foreach (var n in layer.Nodes)
                    if (n.SegmentControl && layer.AllPoses.First().Points.ContainsKey(n.Name))
                        done.Add(ids[n.Name]);
        void Visit(int id)
        {
            var node = nodes[id];
            if (node.Type != "MacroNode" || done.Contains(id)) return;
            if (visiting.Count > 512 || !visiting.Add(id))
                throw new InvalidDataException("Invalid MacroNode chain at " + node.Name);
            List<(int,float)> terms = [];
            int count = (int)node.F("NodesCount");
            for (int j=1;j<=count;j++)
            {
                if (!ids.TryGetValue(node["ChildNode"+j],out int child) || !node.A.ContainsKey("LCC"+j)) break;
                Visit(child);
                terms.Add((child,node.F("LCC"+j)));
            }
            if (count > 0 && terms.Count == count) result.Add(new(id,terms.ToArray()));
            visiting.Remove(id);
            done.Add(id);
        }
        for (int i=0;i<nodes.Length;i++) Visit(i);
        return result.ToArray();
    }

    void UpdateMacros()
    {
        foreach (var macro in macros)
        {
            V point = default;
            foreach (var (child,weight) in macro.Terms) point += position[child]*weight;
            position[macro.Id] = point + nodes[macro.Id].MacroOffset;
        }
    }

    internal Dictionary<string,V> PrepareFrame(int frame, Cache? cache = null)
    {
        if (frame == preparedFrame) return timelinePose;
        if (frame != preparedFrame+1)
        {
            recovery.Clear();
            carried.Clear();
        }
        else foreach (var layer in ragdollLayers)
        {
            // Intervals can overlap or end on different frames. Hold and
            // recover only the layer that has just left its own interval.
            if (layer.Ragdoll.Contains(frame))
            {
                if (recovery.Remove(layer))
                    foreach (var node in layer.Nodes) carried.Remove(node.Name);
                continue;
            }
            if (frame == 0 || !layer.Ragdoll.Contains(frame-1)) continue;
            var points = new Dictionary<string,V>();
            foreach (var n in layer.Nodes)
                if ((n.Type=="Node" || n.Type=="CenterOfMass" && n.Name=="COM" && pivot>=0) &&
                    n.F("Fixed")==0 && Display.TryGetValue(n.Name,out var value))
                    points[n.Name]=carried[n.Name]=value;
            recovery[layer] = new(frame-1,points);
        }
        preparedFrame=frame;
        model.Positions(frame,timelinePose,recovery);
        foreach (var (name,value) in carried)
        {
            if (layers[name].Drives(name,frame))
            {
                carried.Remove(name);
                continue;
            }
            timelinePose[name]=value;
            cache?.Hold(name,frame);
        }
        if (carried.Count>0) model.FollowChildren(timelinePose);
        return timelinePose;
    }

    readonly Dictionary<string,V> anchors = new(), priorPose = new();
    int anchorFrame = -1;
    internal void TimelineStep(Dictionary<string,V> pose, int frame, int tick, SceneData scene, bool advance=true, int phase=0)
    {
        // The editor displays exact keys, unlike Vector's midpoint-buffered
        // animation. Project onto the editor's current subframe, including holds.
        float t = Math.Clamp(((long)tick*scene.Fps+phase-(long)(frame-1)*TickRate)/(float)TickRate,0,1);
        bool interpolate = advance && t < 1 && frame > 0 && clothLinks.Length != 0;
        if (interpolate)
        {
            if (anchorFrame != frame)
            {
                model.Positions(frame-1,priorPose,recovery);
                anchorFrame = frame;
            }
            foreach (var (name,value) in priorPose) anchors[name]=value;
            model.BlendPreview(frame-1,t,anchors,pose);
        }
        Step(pose,frame,1f/TickRate,scene,advance:advance,attachment:interpolate ? anchors : null);
    }

    internal void ShowAnimated(Dictionary<string,V> pose)
    {
        for (int i=0;i<nodes.Length;i++)
            if (!heldPoints.ContainsKey(i) && (wasDriven[i] && !recovery.ContainsKey(layers[nodes[i].Name]) ||
                nodes[i].Type == "Node" && nodes[i].F("Fixed") != 0))
                Display[nodes[i].Name]=pose[nodes[i].Name];
        foreach (var macro in macros)
        {
            V point=default;
            foreach (var (child,weight) in macro.Terms) point+=Display[nodes[child].Name]*weight;
            Display[nodes[macro.Id].Name]=point+nodes[macro.Id].MacroOffset;
        }
    }

    public void Step(Dictionary<string,V> pose, int frame, float dt, SceneData scene, bool interpolated = false, bool advance = true, Dictionary<string,V>? attachment = null)
    {
        currentFrame = frame;
        if (needsContacts) obstacles ??= new BlockContacts(scene,model);
        bool anyRagdoll = ragdollLayers.Any(layer => layer.Ragdoll.Contains(frame));
        var sample = interpolated && frame != lastFrame ? model.Positions(frame) : pose;
        // Live playback can start directly on the first marked frame, or
        // skip the preceding sample. Reconstruct only the incoming keys.
        bool skipped = live && frame > 0 && frame != lastFrame && frame != lastFrame+1;
        var missed = skipped ? model.Positions(frame-1) : null;
        var prior = skipped && anyRagdoll && frame > 1 ? model.Positions(frame-2) : null;
        if (obstacles?.Any==true)
            for (int i=0;i<nodes.Length;i++) lastPose[nodes[i].Name] = Display.GetValueOrDefault(nodes[i].Name,position[i]);
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            if (bodies.TryGetValue(i,out var body))
            {
                previous[i] = position[i];
                // Frame zero is the authored starting transform, before gravity.
                if (!SimulateBlock(i,frame))
                {
                    // Follow keyed animation, or hold the last physical pose
                    // until the next interval on an unanimated shape.
                    var source = blockLayers[n];
                    if (source.LastFrame >= 0 || lastFrame < 0 || frame < lastFrame)
                        body.Align(pose[n.Name],source.RotationAt(frame),clearMotion:true);
                    else if (source.Ragdoll.Contains(lastFrame))
                        body.Align(body.Origin,body.Rotation,clearMotion:true);
                }
                else if (advance && (live || frame > 0)) body.Step(dt,scene);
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
            var owner = layers[n.Name];
            bool ragdoll = owner.Ragdoll.Contains(frame);
            bool clothDriven = !ragdoll && clothLayer[i] is { } layer &&
                (carried.ContainsKey(n.Name) || layer.Drives(n.Name,frame));
            bool held = heldPoints.TryGetValue(i,out var handle) && !clothDriven;
            bool driven = !held && !ragdoll && n.Type == "Node" && (clothLayer[i] == null || clothDriven);
            bool active = n.Type == "Node" && n.F("Fixed") == 0 &&
                (ragdoll || clothLayer[i] != null && !driven);
            // Measure motion once per timeline frame, independent of solver substeps.
            if (ragdoll && active && !held && missed != null && !owner.Ragdoll.Contains(frame-1) &&
                !(continuingCloth && wasDynamic[i]))
            {
                V start = missed[n.Name], before = prior != null && !owner.Ragdoll.Contains(frame-2) ? prior[n.Name] : start;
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
                releaseVelocity[i] = wasDriven[i] && frame == lastFrame + 1
                    ? (key-lastKeyPosition[i])*scene.Fps : V.Zero;
                if (missed != null && !owner.Ragdoll.Contains(frame-1) && (clothLayer[i]?.Drives(n.Name,frame-1) ?? true))
                {
                    V before = missed[n.Name];
                    releaseVelocity[i] = (key-before)*scene.Fps;
                }
                lastKeyPosition[i] = key;
            }
            wasDriven[i] = driven;
            mobile[i] = active && !held;
            if (held || !active || !wasDynamic[i])
            {
                var next = held ? handle.Target : target;
                if (scene.Ground && (held || active)) next = Floor.Limit(n,next,contacts);
                velocity[i] = V.Zero;
                previous[i] = position[i] = next;
            }
            else if (advance)
            {
                previous[i] = position[i];
                // Vector-Unity applies the signed cloth multiplier once per step, before gravity.
                if (clothLayer[i] != null) velocity[i] *= 1f - n.F("Attenuation");
                velocity[i].Y -= scene.Gravity*dt;
                position[i] += velocity[i]*dt;
            }
            wasDynamic[i] = active;
        }
        // A new clip can start far from the XML bind pose. Fit loose cloth
        // without advancing time or turning that displacement into velocity.
        if (lastFrame < 0 && !continuingCloth && clothLinks.Length != 0)
        {
            for (int pass=0;pass<16;pass++)
                foreach (var link in clothLinks)
                    link.Solve(position,mobile[link.A] && clothLayer[link.A]?.Ragdoll.Contains(frame) == false,
                        mobile[link.B] && clothLayer[link.B]?.Ragdoll.Contains(frame) == false);
            for (int i=0;i<nodes.Length;i++)
                if (mobile[i]) previous[i]=position[i];
        }
        continuingCloth = false;
        lastFrame = frame;
        // Cloth links must follow the simulated skeleton, even when their
        // macro endpoint belongs to another animation layer.
        // ModelLine.Iterative projects both endpoints about the same mass
        // center once per tick. A pinned endpoint keeps its share unapplied.
        if (advance)
        {
            if (attachment != null)
                for (int i=0;i<nodes.Length;i++)
                    if (!mobile[i] && !nodes[i].IsBlock && !heldPoints.ContainsKey(i))
                        position[i]=attachment[nodes[i].Name];
            if (anyRagdoll && hasMacroLinks) UpdateMacros();
            foreach (var link in anyRagdoll ? links : clothLinks)
                if (mobile[link.A] || mobile[link.B])
                    link.Solve(position,mobile[link.A],mobile[link.B]);
            if (attachment != null)
                for (int i=0;i<nodes.Length;i++)
                    if (!mobile[i] && !nodes[i].IsBlock && !heldPoints.ContainsKey(i))
                        position[i]=pose[nodes[i].Name];
            if (obstacles?.Any==true)
            {
                for (int i=0;i<nodes.Length;i++) Display[nodes[i].Name] = position[i];
                bool Mobile(string name) => mobile[ids[name]] || (live || frame > 0) && bodies.ContainsKey(ids[name]) && SimulateBlock(ids[name],frame) ||
                    heldPoints.ContainsKey(ids[name]) && !wasDriven[ids[name]];
                V Contact(string name,V point,V push)
                {
                    int id=ids[name];
                    return mobile[id] ? Floor.Platform(point,ref previous[id],push) : point;
                }
                obstacles.Resolve(Display,lastPose,Mobile,OtherPose,rotation:OtherRotation ?? Rotation,contact:Contact);
                foreach (var (id,block) in bodies)
                {
                    if (!SimulateBlock(id,frame)) continue;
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
                    if (mobile[i] && contacts.Contains(nodes[i].Name)) Floor.Contact(ref position[i],ref previous[i]);
        }
        if (anyRagdoll && pivot >= 0)
            foreach (int i in helpers)
                if (layers[nodes[i].Name].Ragdoll.Contains(frame) && !heldPoints.ContainsKey(i) && nodes[i].F("Fixed") == 0)
                {
                    position[i] = position[pivot] + new V(-1,1,0);
                    previous[i] = previous[pivot] + new V(-1,1,0);
                }
        UpdateMacros();
        for (int i = 0; i < nodes.Length; i++)
        {
            if (advance && mobile[i]) velocity[i] = (position[i]-previous[i])/dt;
            Display[nodes[i].Name] = position[i];
        }
        if (obstacles?.Any==true && nodes.Length!=bodies.Count)
            obstacles.Resolve(Display,lastPose,name => !nodes[ids[name]].IsBlock && nodes[ids[name]].F("Fixed")==0,
                OtherPose,rotation:OtherRotation ?? Rotation);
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


        internal BakeTrack(SceneData scene, Model model, bool solid)
        {
            sim = new Simulation(model,false,bakeBlocks:true);
            var names = sim.nodes.Where(n => (n.Type == "Node" || n.Type == "CenterOfMass" &&
                n.Name == "COM" && sim.pivot >= 0) && n.F("Fixed") == 0 &&
                (solid || sim.layers[n.Name].Ragdoll.Count > 0 || n.F("Cloth") != 0)).Select(n => n.Name).ToArray();
            cache = new Cache(names,solid || names.Length > 0 ? new V[scene.End+1][] : [Array.Empty<V>()]);
            foreach (int id in sim.bodies.Keys)
                cache.Blocks.Add(sim.nodes[id].Name,new BlockTransform[scene.End+1]);
        }

        internal void Prepare(int f) => pose = sim.PrepareFrame(f,cache);

        internal void Store(int f)
        {
            cache.Frames[f] = cache.Names.Select(n => sim.Display[n]).ToArray();
            foreach (var (id,body) in sim.bodies)
            {
                string name = sim.nodes[id].Name;
                // Apply previously baked keys after the final substep without
                // losing the momentum needed for the next unbaked frame.
                if (sim.blockLayers.TryGetValue(sim.nodes[id],out var layer) && !layer.Ragdoll.Contains(f) &&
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
        // Accumulate whole Vector ticks. A 24 fps timeline alternates 2 and 3
        // ticks, and above 60 fps some frames only sample the current state.
        int remainder = 0, tick = 0;
        for (int f=0;active.Length>0 && f<=scene.End;f++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var t in active) t.Prepare(f);
            if (f > 0) remainder += TickRate;
            int steps = remainder / scene.Fps;
            remainder %= scene.Fps;
            for (int i=0; i<Math.Max(1,steps);i++)
            {
                if (steps>0) tick++;
                foreach (var t in active) t.sim.TimelineStep(t.pose,f,tick,scene,steps>0);
            }
            foreach (var t in active) t.Store(f);
        }
        return tracks.Select(t => t.cache).ToArray();
    }
}
