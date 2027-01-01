using static System.MathF;
namespace Gymnast_Tool_Suite.Core;

internal static class Constraints
{
    internal readonly record struct Link(Element A, Element B, float Length)
    {
        public Element Other(Element x) => A == x ? B : A;
    }
    public static void Solve(Dictionary<Element, V> positions, Link[] links, HashSet<Element> moving, HashSet<Element> locked)
    {
        var graph = new Dictionary<Element, List<Link>>();
        foreach (var edge in links)
        {
            if (!graph.TryGetValue(edge.A, out var a)) graph[edge.A] = a = [];
            if (!graph.TryGetValue(edge.B, out var b)) graph[edge.B] = b = [];
            a.Add(edge); b.Add(edge);
        }
        if (moving.Count == 1)
        {
            var grab = moving.First();
            if (!graph.ContainsKey(grab)) return;
            if (TrySwivel(grab, positions, graph, locked) ||
               TryLimb(grab, positions, graph, locked) ||
               TryTerminalGroup(grab, positions, graph, locked) ||
               TryChain(grab, positions, graph, locked)) return;
        }

        // Propagate through the affected component only. Pinned vertices are boundaries.
        var distance = moving.ToDictionary(x => x, _ => 0);
        Queue<Element> pending = new(moving);
        while (pending.TryDequeue(out var x))
        {
            if (!graph.TryGetValue(x, out var adjacent) || locked.Contains(x)) continue;
            foreach (var link in adjacent)
            {
                var y = link.Other(x);
                if (distance.TryAdd(y, distance[x] + 1)) pending.Enqueue(y);
            }
        }
        float Mobility(Element x)
        {
            if (locked.Contains(x)) return 0;
            if (moving.Contains(x)) return .004f;
            var rank = x.F("Rank");
            var inertia = 1 + Max(0, distance[x] - 1) * .6f;
            return (1 + Min(8, Max(rank, 0)) * .12f) / (inertia * inertia * Sqrt(Max(.1f, x.F("Mass", 1))));
        }
        var active = links.Where(e => distance.ContainsKey(e.A) && distance.ContainsKey(e.B))
            .Select(e => (edge: e, a: Mobility(e.A), b: Mobility(e.B), rest: e.B.Position - e.A.Position))
            .Where(x => x.a + x.b > 0).ToArray();
        if (active.Length == 0) return;
        // Alternate traversal so XML element order doesn't bias the last joint.
        for (int pass = 0; pass < 160; pass++)
        {
            float error = 0;
            for (int i = 0; i < active.Length; i++)
            {
                var (e, wa, wb, rest) = active[pass % 2 == 0 ? i : active.Length - 1 - i];
                var delta = positions[e.B] - positions[e.A];
                float length = delta.Length(), residual = length - e.Length;
                error = Max(error, Abs(residual));
                if (Abs(residual) < .00001f) continue;
                V dir = length > 1e-6f ? delta / length : Unit(rest, V.UnitX);
                V correction = dir * (residual / (wa + wb));
                positions[e.A] += wa * correction;
                positions[e.B] -= wb * correction;
            }
            if (error < .0005f) break;
        }
    }

    static V Unit(V v, V fallback) => v.LengthSquared() > 1e-10f ? V.Normalize(v) : fallback;

    // A hinge with stationary neighbours is on the circle where the two
    // length spheres intersect. Project the dragged point onto that circle.
    static bool TrySwivel(Element grab, Dictionary<Element, V> pos, Dictionary<Element, List<Link>> graph, HashSet<Element> locked)
    {
        if (graph[grab].Count != 2) return false;
        var first = graph[grab][0]; var second = graph[grab][1];
        if (first.Other(grab).F("Rank") > second.Other(grab).F("Rank")) (first, second) = (second, first);
        var root = first.Other(grab); var tip = second.Other(grab);
        bool ranked = root.F("Rank") < grab.F("Rank") && grab.F("Rank") < tip.F("Rank");
        if (!(locked.Contains(root) && locked.Contains(tip)) && !(ranked && graph[tip].Count >= 3)) return false;
        var line = pos[tip] - pos[root]; float span = line.Length();
        float a = first.Length, b = second.Length;
        if (span < 1e-5f || span > a + b + .001f || span < Abs(a - b) - .001f) return false;
        var axis = line / span;
        float along = (a * a - b * b + span * span) / (2 * span);
        float radius = Sqrt(Max(0, a * a - along * along));
        if (radius < .01f && !locked.Contains(tip)) return false;
        var center = pos[root] + axis * along;
        V Project(V p) => p - center - axis * V.Dot(p - center, axis);
        var fallback = V.Normalize(V.Cross(axis, Abs(axis.Y) < .9f ? V.UnitY : V.UnitX));
        pos[grab] = center + radius * Unit(Project(pos[grab]), Unit(Project(grab.Position), fallback));
        return true;
    }

    // A triangulated terminal group attached by one ranked link (the head
    // on Vector's rig) should tilt as a unit without disturbing the spine.
    static bool TryTerminalGroup(Element grab, Dictionary<Element, V> pos, Dictionary<Element, List<Link>> graph, HashSet<Element> locked)
    {
        if (graph[grab].Count < 3) return false;
        var parents = graph[grab].Select(e => e.Other(grab)).Where(n => n.F("Rank") < grab.F("Rank")).ToArray();
        if (parents.Length != 1) return false;
        var parent = parents[0];
        var baseNode = graph[parent].Count(l => l.Other(parent).F("Rank") > parent.F("Rank")) >= 3 &&
            graph[parent].Any(l => l.Other(parent).F("Rank") == parent.F("Rank")) == false &&
            graph[parent].All(l => l.Other(parent).F("Rank") <= parent.F("Rank") || graph[l.Other(parent)].Count >= 3)
            ? parent : grab;
        if (locked.Contains(baseNode)) return false;
        foreach (var join in graph[baseNode])
        {
            var anchor = join.Other(baseNode);
            if (anchor.F("Rank") >= baseNode.F("Rank")) continue;
            var cluster = new HashSet<Element> { baseNode };
            var queue = new Queue<Element>(); queue.Enqueue(baseNode);
            while (queue.TryDequeue(out var x))
            {
                foreach (var edge in graph[x])
                {
                    if (edge == join) continue;
                    var n = edge.Other(x);
                    if (n == anchor || locked.Contains(n) || n.F("Rank") < baseNode.F("Rank") || cluster.Count > 16) return false;
                    if (cluster.Add(n)) queue.Enqueue(n);
                }
            }
            if (!cluster.Contains(grab) || cluster.Count < 3 || cluster.Any(n => graph[n].Count < 2)) return false;
            var origin = pos[anchor];
            V prev = Unit(grab.Position - origin, V.UnitY), target = Unit(pos[grab] - origin, prev);
            V cross = V.Cross(prev, target);
            var axis = Unit(cross, V.Normalize(V.Cross(prev, Abs(prev.Y) < .9f ? V.UnitY : V.UnitX)));
            var rotation = System.Numerics.Quaternion.CreateFromAxisAngle(axis, Atan2(cross.Length(), V.Dot(prev, target)));
            var delta = V.Transform(Unit(baseNode.Position - origin, V.UnitY) * join.Length - (baseNode.Position - origin), rotation);
            foreach (var n in cluster) pos[n] = origin + V.Transform(n.Position - origin, rotation) + delta;
            return true;
        }
        return false;
    }

    // Transport the bend plane instead of flipping the hinge as the limb folds.
    internal static V Bend(V previous, V axis, V bend)
    {
        bend -= previous * V.Dot(previous, bend);
        var fallback = V.Cross(previous, Abs(previous.Z) < .9f ? V.UnitZ : V.UnitY);
        bend = Unit(bend, V.Normalize(fallback));
        var turn = V.Cross(previous, axis);
        float dot = V.Dot(previous, axis);
        if (dot > -.9999f) bend += V.Cross(turn, bend) + V.Cross(turn, V.Cross(turn, bend)) / (1 + dot);
        return Unit(bend - axis * V.Dot(bend, axis), V.Normalize(V.Cross(axis, Abs(axis.Z) < .9f ? V.UnitZ : V.UnitY)));
    }

    // Forward/backward reaching for a simple chain ending at a fixed point.
    static bool TryChain(Element grab, Dictionary<Element, V> pos, Dictionary<Element, List<Link>> graph, HashSet<Element> locked)
    {
        if (graph[grab].Count != 1) return false;
        var chain = new List<Element> { grab }; var lengths = new List<float>();
        var visited = new HashSet<Element> { grab };
        while (!locked.Contains(chain[^1]))
        {
            var node = chain[^1];
            if (graph[node].Count > 2) return false;
            var link = graph[node].FirstOrDefault(e => !visited.Contains(e.Other(node)));
            if (link.Length <= 0) return false;
            var next = link.Other(node); visited.Add(next); chain.Add(next); lengths.Add(link.Length);
        }
        var goal = pos[grab]; var root = pos[chain[^1]];
        V dir = Unit(goal - root, Unit(grab.Position - root, V.UnitX));
        if (V.Distance(root, goal) >= lengths.Sum())
        {
            for (int i = lengths.Count - 1; i >= 0; i--) pos[chain[i]] = pos[chain[i + 1]] + dir * lengths[i];
            return true;
        }
        // Break a perfectly straight singularity deterministically.
        if (chain.Skip(1).All(n => V.Cross(n.Position - root, dir).LengthSquared() < 1e-6f))
        {
            var pole = V.Normalize(V.Cross(dir, Abs(dir.Z) < .9f ? V.UnitZ : V.UnitY));
            for (int i = 1; i < lengths.Count; i++) pos[chain[i]] += pole * lengths[i] * .2f * Sin(PI * i / lengths.Count);
        }
        for (int pass = 0; pass < 80; pass++)
        {
            pos[grab] = goal;
            for (int i = 0; i < lengths.Count - 1; i++) pos[chain[i + 1]] = pos[chain[i]] + Unit(pos[chain[i + 1]] - pos[chain[i]], -dir) * lengths[i];
            for (int i = lengths.Count - 1; i >= 0; i--) pos[chain[i]] = pos[chain[i + 1]] + Unit(pos[chain[i]] - pos[chain[i + 1]], dir) * lengths[i];
            if (V.DistanceSquared(pos[grab], goal) < 1e-6f) break;
        }
        return true;
    }

    // Find a terminal cluster (e.g. palm or foot) attached through one hinge.
    // A ranked chain runs from the lower-ranked base toward the hand. With no
    // rank data only infer this direction from a fixed base or a terminal point.
    static bool TryLimb(Element grab, Dictionary<Element, V> pos, Dictionary<Element, List<Link>> graph, HashSet<Element> locked)
    {
        if (!graph.ContainsKey(grab)) return false;
        var queue = new Queue<Element>(); queue.Enqueue(grab);
        HashSet<Element> seen = [grab];
        while (queue.TryDequeue(out var tip))
        {
            foreach (var lower in graph[tip])
            {
                var hinge = lower.Other(tip);
                if (locked.Contains(hinge)) continue;
                if (hinge.F("Rank") <= tip.F("Rank") && seen.Add(hinge)) queue.Enqueue(hinge);
                if (graph[hinge].Count != 2) continue;
                var upper = graph[hinge][0] == lower ? graph[hinge][1] : graph[hinge][0];
                var root = upper.Other(hinge);
                if (root == tip) continue;
                bool ranked = root.F("Rank") < hinge.F("Rank") && hinge.F("Rank") < tip.F("Rank");
                if (!ranked && !locked.Contains(root) && (tip != grab || graph[tip].Count != 1 || graph[root].Count != 1)) continue;
                var cluster = new HashSet<Element> { tip };
                var todo = new Queue<Element>(); todo.Enqueue(tip);
                bool valid = true;
                while (valid && todo.TryDequeue(out var x))
                {
                    foreach (var e in graph[x])
                    {
                        if (e == lower) continue;
                        var y = e.Other(x);
                        if (y == root || y == hinge || locked.Contains(y) || ranked && y.F("Rank") < tip.F("Rank")) { valid = false; break; }
                        if (cluster.Add(y)) todo.Enqueue(y);
                    }
                }
                if (!valid || !cluster.Contains(grab)) continue;
                var origin = pos[root];
                var old = tip.Position - origin;
                var target = tip.Position + pos[grab] - grab.Position - origin;
                var previous = Unit(old, V.UnitX);
                var axis = Unit(target, previous);
                float a = upper.Length, b = lower.Length;
                float reach = Math.Clamp(target.Length(), Abs(a - b), a + b);
                var bend = Bend(previous,axis,hinge.Position-origin);
                float along = reach < 1e-6f ? 0 : (a * a - b * b + reach * reach) / (2 * reach);
                pos[hinge] = origin + axis * along + bend * Sqrt(Max(0, a * a - along * along));
                var translation = origin + axis * reach - tip.Position;
                foreach (var point in cluster) pos[point] = point.Position + translation;
                return true;
            }
        }
        return false;
    }
}
