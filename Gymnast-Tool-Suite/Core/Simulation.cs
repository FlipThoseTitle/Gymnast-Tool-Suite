using System.Threading;
namespace Gymnast_Tool_Suite.Core;

internal static class Floor
{
    public static bool Enabled(Element n) => n.Type == "Cube" || n.F("Collisible", 1) != 0;
    // A straight collidable edge stays above the plane exactly when both
    // endpoints do. A disabled edge adds no constraint of its own.
    public static HashSet<string> Contacts(IEnumerable<Element> items)
    {
        HashSet<string> contacts = [];
        foreach (var item in items)
        {
            if (item.Point && Enabled(item)) contacts.Add(item.Name);
            if (item.Type == "Edge" && item.F("Collisible") != 0)
            {
                contacts.Add(item["End1"]); contacts.Add(item["End2"]);
            }
        }
        return contacts;
    }

    public static float Height(Element n) => n.Type == "Cube" ? n.F("SizeY") * .5f : 0;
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
    readonly (int A, int B, float Length)[] links;
    BlockContacts? obstacles;
    readonly Dictionary<string,V> lastPose = [];
    public Func<Model,Dictionary<string,V>>? OtherPose;
    readonly HashSet<string> contacts;
    readonly V[] position, velocity, previous;
    readonly float[] inverseMass;
    readonly bool[] wasDynamic, wasDriven;
    readonly Part?[] clothLayer;
    readonly V[] lastKeyPosition, releaseVelocity;
    int lastFrame = -1;
    readonly HashSet<int> ragdollFrames;
    readonly Dictionary<int,(V Target, V Speed, double Time)> heldPoints = [];
    readonly Dictionary<string,int> ids;

    public void Grab(string name, V target, double now)
    {
        if (!ids.TryGetValue(name, out int i)) return;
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
    }

    public readonly Dictionary<string,V> Display = [];

    public Simulation(Model model, bool live)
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
        links = model.Items.Where(e => e.Type == "Edge" && e.F("Length") > 0 &&
            ids.ContainsKey(e["End1"]) && ids.ContainsKey(e["End2"]))
            .Select(e => (ids[e["End1"]],ids[e["End2"]],e.F("Length"))).ToArray();
        position = nodes.Select(n => n.Position).ToArray();
        velocity = new V[nodes.Length]; previous = new V[nodes.Length];
        inverseMass = new float[nodes.Length]; wasDynamic = new bool[nodes.Length];
    }

    public void Step(Dictionary<string,V> pose, int frame, float dt, SceneData scene)
    {
        obstacles ??= new BlockContacts(scene,model);
        bool ragdoll = ragdollFrames.Contains(frame);
        if (obstacles.Any)
            for (int i=0;i<nodes.Length;i++) lastPose[nodes[i].Name] = Display.GetValueOrDefault(nodes[i].Name,position[i]);
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            V target = pose[n.Name];
            bool driven = !ragdoll && clothLayer[i]?.Drives(n.Name,frame) == true;
            bool held = heldPoints.TryGetValue(i,out var handle) && !driven;
            bool active = n.Type == "Cube" ? live : n.Type == "Node" && n.F("Fixed") == 0 &&
                (ragdoll || clothLayer[i] != null && !driven);
            // Measure motion once per timeline frame, independent of solver
            // substeps. An isolated key or a timeline jump starts at rest.
            if (driven && frame != lastFrame)
            {
                releaseVelocity[i] = wasDriven[i] && frame == lastFrame + 1
                    ? (target - lastKeyPosition[i]) * scene.Fps : V.Zero;
                lastKeyPosition[i] = target;
            }
            if (active && wasDriven[i] && frame == lastFrame + 1)
            {
                velocity[i] = releaseVelocity[i];
                wasDynamic[i] = true;
            }
            wasDriven[i] = driven;
            inverseMass[i] = active && !held ? 1 / Math.Max(.001f,n.F("Mass",1)) : 0;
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
                float damping = Math.Clamp(n.F("Attenuation",.006f),0,1);
                velocity[i] *= MathF.Pow(1-damping,dt*60);
                velocity[i].Y -= scene.Gravity*dt;
                position[i] += velocity[i]*dt;
            }
            wasDynamic[i] = active;
        }
        lastFrame = frame;
        // Project length constraints repeatedly, distributing corrections by mass.
        for (int pass = 0; pass < 8; pass++)
        {
            foreach (var (a,b,length) in links)
            {
                float sum = inverseMass[a] + inverseMass[b];
                if (sum <= 0) continue;
                var delta = position[b]-position[a];
                float distance = delta.Length();
                if (distance < 1e-6f) continue;
                var correction = delta*((distance-length)/(distance*sum));
                position[a] += correction*inverseMass[a];
                position[b] -= correction*inverseMass[b];
            }
            if (obstacles.Any && (pass==0 || pass==7))
            {
                for (int i=0;i<nodes.Length;i++) Display[nodes[i].Name] = position[i];
                bool Mobile(string name) => inverseMass[ids[name]] > 0 || heldPoints.ContainsKey(ids[name]) && !wasDriven[ids[name]];
                obstacles.Resolve(Display,lastPose,Mobile,OtherPose);
                for (int i=0;i<nodes.Length;i++) position[i] = Display[nodes[i].Name];
            }
            if (scene.Ground)
                for (int i = 0; i < nodes.Length; i++)
                    if (inverseMass[i] > 0) position[i] = Floor.Limit(nodes[i],position[i],contacts);
        }
        for (int i = 0; i < nodes.Length; i++)
        {
            if (inverseMass[i] > 0)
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
        if (obstacles.Any && !live)
        {
            // Animated drivers must also stop at a fixed obstacle, even when
            // they are kinematic outside the marked ragdoll frames.
            obstacles.Resolve(Display,lastPose,name => nodes[ids[name]].Type != "Cube");
        }
        if (scene.Ground)
            foreach (var node in nodes)
                if (node.Type == "MacroNode") Display[node.Name] = Floor.Limit(node,Display[node.Name],contacts);
    }

    internal sealed record Cache(string[] Names, V[][] Frames)
    {
        public void Read(int frame, Dictionary<string,V> output, float blend = 0)
        {
            var points = Frames[Math.Min(frame,Frames.Length-1)];
            var next = blend > 0 && frame + 1 < Frames.Length ? Frames[frame+1] : points;
            for (int i=0;i<Names.Length;i++)
                output[Names[i]] = blend > 0 ? V.Lerp(points[i],next[i],blend) : points[i];
        }
    }
    public static Cache Bake(SceneData scene, Model model, CancellationToken token)
    {
        var sim = new Simulation(model,false);
        int steps = Math.Max(1,(int)Math.Ceiling(60d/scene.Fps));
        // Only store simulated point tracks. Static geometry and animated
        // drivers come from the editor at display time.
        bool solid = scene.Models.Any(m => m.Items.Any(e => e.Type == "Cube"));
        var names = sim.nodes.Where(n => n.Type == "Node" && n.F("Fixed") == 0 &&
            (solid || sim.ragdollFrames.Count > 0 || n.F("Cloth") != 0)).Select(n => n.Name).ToArray();
        if (names.Length == 0) return new([], [Array.Empty<V>()]);
        var frames = new V[scene.End+1][];
        for (int f=0; f<=scene.End; f++)
        {
            token.ThrowIfCancellationRequested();
            var pose = model.Positions(f);
            for (int i=0; i<(f==0 ? 1 : steps);i++) sim.Step(pose,f,1f/(scene.Fps*steps),scene);
            frames[f] = names.Select(n => sim.Display[n]).ToArray();
        }
        return new(names,frames);
    }
}
