using System.Threading;

namespace Gymnast_Tool_Suite.Core;

internal enum RigStructure { Automatic, FlexibleChain, Frame }
internal sealed record MuscleOptions(int Rigidity = 35, int Stability = 60,
    bool Preserve = true, bool Mobility = true, bool Symmetry = true, bool Physics = true,
    RigStructure Structure = RigStructure.Automatic);

internal sealed record MusclePlan(Element[] Add, Element[] Remove, int Chains, int Branches, int Clusters,
    int MirrorPairs, int Candidates, int Trials, int Protected, int Components, int BodyLinks, int Kept)
{
    internal static (string,string) Endpoints(Element e) => string.CompareOrdinal(e["End1"],e["End2"]) < 0
        ? (e["End1"],e["End2"]) : (e["End2"],e["End1"]);
    internal HashSet<(string,string)> Replacements { get; } =
        Add.Select(Endpoints).Intersect(Remove.Select(Endpoints)).ToHashSet();
}

// Work on a private snapshot. The only changes sent back to the editor are
// ordinary length constraints and the names of explicitly replaceable links.
internal sealed partial class AutomaticMuscles
{
    readonly record struct Pair(int A, int B)
    {
        public static Pair Of(int a, int b) => a < b ? new(a,b) : new(b,a);
    }
    sealed record Candidate(Pair Link, int Hops, float Length, double Priority);
    sealed record Bundle(Candidate[] Links, double Priority);
    readonly MuscleOptions options;
    readonly CancellationToken token;
    readonly Element[] nodes, retained, remove;
    readonly HashSet<string> names;
    readonly Dictionary<string,int> ids;
    readonly HashSet<int>[] graph;
    readonly HashSet<Pair> occupied = [];
    readonly int[] component, mirror;
    readonly List<List<int>> components = [];
    readonly Dictionary<Pair,Candidate> candidates = [];
    readonly List<Bundle> bundles = [];
    readonly int protectedCount, insertionIndex;
    readonly Dictionary<int,Dictionary<int,int>> branchesAt = [];
    readonly Dictionary<Pair,int> bodyPattern = [];
    int body = -1;
    int chains, branches, clusters, trials;

    internal static MusclePlan Plan(Model model, Part part, IReadOnlySet<string>? selection,
        MuscleOptions options, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var generator = new AutomaticMuscles(model, part, selection, options, token);
        return generator.Generate();
    }

    AutomaticMuscles(Model model, Part part, IReadOnlySet<string>? selection, MuscleOptions settings, CancellationToken cancellation)
    {
        options = settings;
        token = cancellation;
        names = model.Items.Select(e => e.Name).ToHashSet();
        nodes = (selection == null ? part.Items : model.Items.Where(e => selection.Contains(e.Name)))
            .Where(e => e.Type == "Node").ToArray();
        if (nodes.Length < 3) throw new InvalidDataException("Choose at least three regular nodes connected by edges.");
        if (nodes.Any(n => !float.IsFinite(n.Position.LengthSquared()) || !float.IsFinite(n.F("Mass",1)*2)))
            throw new InvalidDataException("Some node positions or masses are too large. Check their values before generating muscles.");
        ids = nodes.Select((n,i) => (n.Name,i)).ToDictionary(x => x.Name,x => x.i);
        graph = nodes.Select(_ => new HashSet<int>()).ToArray();
        component = Enumerable.Repeat(-1,nodes.Length).ToArray();
        mirror = Enumerable.Range(0,nodes.Length).ToArray();
        var references = model.Items.SelectMany(e => e.A.Where(a => Element.Reference(a.Key)).Select(a => a.Value)).ToHashSet();
        var local = part.Items.ToHashSet();
        List<Element> keep = [], replace = [];
        foreach (var link in model.Items)
        {
            if (link.Type is not ("Edge" or "Muscle") || !ids.TryGetValue(link["End1"], out int a) ||
                !ids.TryGetValue(link["End2"], out int b) || a == b) continue;
            if (link.Type == "Edge")
            {
                graph[a].Add(b);
                graph[b].Add(a);
            }
            else if (!settings.Preserve && local.Contains(link) && !references.Contains(link.Name))
            {
                replace.Add(link);
                continue;
            }
            else if (!settings.Preserve) protectedCount++;
            occupied.Add(Pair.Of(a,b));
            keep.Add(link);
        }
        Analyze();
        RecognizeSkeleton();
        var bodyNodes = bodyPattern.Keys.SelectMany(pair => new[] { pair.A, pair.B }).ToHashSet();
        foreach (var link in replace)
        {
            int a = ids[link["End1"]], b = ids[link["End2"]];
            // A recognized body uses only its known paths. Do not strip
            // attached gear or custom limbs that are outside that pattern.
            bool outsidePattern = body >= 0 && component[a] == body &&
                (!bodyNodes.Contains(a) || !bodyNodes.Contains(b));
            if (!outsidePattern && component[a] >= 0 && component[a] == component[b] &&
                components[component[a]].Count >= 3) continue;
            protectedCount++;
            keep.Add(link);
            occupied.Add(Pair.Of(a,b));
        }
        var kept = keep.ToHashSet();
        retained = model.Items.Where(kept.Contains).ToArray();
        // The solver visits links in XML order. Preview the exact insertion
        // point, even when later XML layers contain links to these nodes.
        insertionIndex = model.Parts.Take(model.Parts.IndexOf(part)+1).Sum(p => p.Items.Count(kept.Contains));
        remove = replace.Where(e => !kept.Contains(e)).ToArray();
    }

    MusclePlan Generate()
    {
        if (!components.Any(c => c.Count >= 3))
            throw new InvalidDataException("Create a chain of at least two edges within the chosen scope first.");
        if (options.Symmetry) FindMirrors();
        FindCandidates();
        var chosen = SelectBundles(bundles);
        if (options.Physics && chosen.Count > 0) chosen = Optimize(chosen);
        return new(MakeMuscles(chosen), remove, chains, branches, clusters, mirror.Where((m,i) => m > i).Count(),
            candidates.Count, trials, protectedCount, components.Count, bodyPattern.Count, retained.Count(e => e.Type == "Muscle"));
    }

    Element[] MakeMuscles(List<Bundle> chosen)
    {
        var taken = new HashSet<string>(names);
        int next = 0;
        // Use the same sequence during trials and on commit.
        return chosen.SelectMany(b => b.Links).OrderBy(c => bodyPattern.GetValueOrDefault(c.Link,int.MaxValue)).Select(c =>
        {
            string name;
            do name = "Muscle-" + ++next; while (!taken.Add(name));
            var link = Element.Create(name, "Muscle");
            link["End1"] = nodes[c.Link.A].Name;
            link["End2"] = nodes[c.Link.B].Name;
            link["Fixed"] = link["Collisible"] = "0";
            link["Visible"] = "1";
            link.Set("Length", c.Length);
            return link;
        }).ToArray();
    }

    void Analyze()
    {
        // Decompose into maximal paths between terminals or junctions. A closed
        // loop containing only degree-two nodes counts as one chain.
        for (int i = 0; i < nodes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (component[i] >= 0 || graph[i].Count == 0) continue;
            List<int> members = [i];
            component[i] = components.Count;
            int ends = 0;
            for (int j = 0; j < members.Count; j++)
            {
                int a = members[j];
                if (graph[a].Count > 2) branches++;
                if (graph[a].Count != 2) ends += graph[a].Count;
                foreach (int b in graph[a])
                    if (component[b] < 0) { component[b] = component[i]; members.Add(b); }
            }
            chains += Math.Max(1, ends / 2);
            components.Add(members);
        }
        // Label the routes left when a junction is removed. Only crossing
        // between separate appendages needs protection, not every path that
        // passes through a wrist, ankle or a joint on the spine.
        for (int i = 0; i < nodes.Length; i++)
        {
            if (graph[i].Count <= 2) continue;
            token.ThrowIfCancellationRequested();
            Dictionary<int,int> groups = [];
            HashSet<int> visited = [i];
            List<int> sizes = [];
            foreach (var start in graph[i])
            {
                if (!visited.Add(start)) continue;
                int size = 0;
                Queue<int> queue = new();
                queue.Enqueue(start);
                while (queue.TryDequeue(out int v))
                {
                    token.ThrowIfCancellationRequested();
                    size++;
                    if (graph[i].Contains(v)) groups[v] = sizes.Count;
                    foreach (var n in graph[v]) if (visited.Add(n)) queue.Enqueue(n);
                }
                sizes.Add(size);
            }
            if (sizes.Count < 2) continue;
            // A unique, substantial trunk can support an attached limb.
            int trunk = sizes.IndexOf(sizes.Max());
            if (sizes[trunk] >= 3 && sizes.Count(s => s == sizes[trunk]) == 1)
                foreach (var key in groups.Keys)
                    if (groups[key] == trunk) groups[key] = -1;
            branchesAt.Add(i,groups);
        }
    }

    // Recognize the shared torso and limb paths by both names and actual
    // structural edges. Never assume a model is humanoid from its filename.
    void RecognizeSkeleton()
    {
        bool Linked(string a,string b) => ids.TryGetValue(a,out int i) && ids.TryGetValue(b,out int j) && graph[i].Contains(j);
        if (!Linked("NNeck","NChest") || !Linked("NChest","NStomach") || !Linked("NHead","NNeck")) return;
        foreach (string side in new[] { "_1", "_2" })
            if (!Linked("NStomach","NHip"+side) || !Linked("NHip"+side,"NKnee"+side) ||
                !Linked("NKnee"+side,"NAnkle"+side) || !Linked("NNeck","NShoulder"+side) ||
                !Linked("NShoulder"+side,"NElbow"+side) || !Linked("NElbow"+side,"NWrist"+side)) return;
        body = component[ids["NNeck"]];
        for (int i = 0; i < SkeletonMuscles.Pairs.Length; i++)
        {
            var (a,b) = SkeletonMuscles.Pairs[i];
            if (ids.TryGetValue(a,out int u) && ids.TryGetValue(b,out int v) && component[u] == body && component[v] == body)
                bodyPattern[Pair.Of(u,v)] = i;
        }
    }

    void FindMirrors()
    {
        // Prefer explicit side labels. For unnamed rigs try reflections in the
        // three axis-aligned midplanes, requiring reciprocal structural matches.
        int[] best = (int[])mirror.Clone();
        int score = 0;
        int[]? labels = null;
        void Consider(int[] map)
        {
            if (labels != null)
                for (int i = 0; i < map.Length; i++)
                    if (labels[i] != i) map[i] = labels[i];
            var valid = map.Select((j,i) => j >= 0 && map[j] == i && graph[i].Count > 0 &&
                graph[i].Count == graph[j].Count && graph[i].All(k => graph[j].Contains(map[k]))).ToArray();
            for (int i = 0; i < map.Length; i++)
                if (!valid[i] || !valid[map[i]]) map[i] = i;
            // If a missing fingertip invalidates a hand, check the wrist again
            // as well. A removed pairing can affect either side of the rig.
            Queue<int> pending = new(Enumerable.Range(0,map.Length));
            while (pending.TryDequeue(out int i))
            {
                token.ThrowIfCancellationRequested();
                int j = map[i];
                if (j == i || graph[i].All(k => graph[j].Contains(map[k]))) continue;
                map[i] = i;
                map[j] = j;
                foreach (int n in graph[i]) pending.Enqueue(n);
                foreach (int n in graph[j]) pending.Enqueue(n);
            }
            int matched = map.Where((j,i) => j != i).Count();
            if (matched <= score) return;
            score = matched;
            for (int i = 0; i < nodes.Length; i++) best[i] = valid[i] ? map[i] : i;
        }
        int Partner(string name, int i)
        {
            foreach (var (left,right) in new[] { ("_1","_2"), ("_L","_R"), (".L",".R"), ("Left","Right"), ("left","right") })
            {
                var other = name.EndsWith(left,StringComparison.Ordinal) ? name[..^left.Length] + right
                    : name.EndsWith(right,StringComparison.Ordinal) ? name[..^right.Length] + left
                    : left.Length > 2 && name.StartsWith(left,StringComparison.Ordinal) ? right + name[left.Length..]
                    : right.Length > 2 && name.StartsWith(right,StringComparison.Ordinal) ? left + name[right.Length..] : name;
                if (other != name && ids.TryGetValue(other, out int j)) return j;
            }
            return i;
        }
        Consider(nodes.Select((n,i) => Partner(n.Name,i)).ToArray());
        labels = (int[])best.Clone();
        var p = nodes.Select(n => n.Position).ToArray();
        var bounds = components.Select(c => (Min:c.Select(i => p[i]).Aggregate(V.Min), Max:c.Select(i => p[i]).Aggregate(V.Max))).ToArray();
        for (int axis = 0; axis < 3; axis++)
        {
            int[] map = Enumerable.Repeat(-1,nodes.Length).ToArray();
            for (int i = 0; i < p.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                if (component[i] < 0) continue;
                var (min,max) = bounds[component[i]];
                V target = p[i];
                target[axis] = min[axis] + max[axis] - target[axis];
                float tolerance = V.DistanceSquared(min,max) * .0004f;
                foreach (int j in components[component[i]])
                {
                    if ((j & 255) == 0) token.ThrowIfCancellationRequested();
                    if (graph[i].Count != graph[j].Count) continue;
                    float error = V.DistanceSquared(target,p[j]);
                    if (error < tolerance) { map[i] = j; tolerance = error; }
                }
            }
            Consider(map);
        }
        Array.Copy(best,mirror,nodes.Length);
    }
}
