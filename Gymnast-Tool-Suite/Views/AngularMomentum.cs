namespace Gymnast_Tool_Suite.Views;

internal readonly record struct Momentum(V Center, V Angular, float Radius, float Mass)
{
    internal static Momentum? Measure(Element[] nodes, Dictionary<string,V> pose,
        IReadOnlyDictionary<string,V> before, IReadOnlyDictionary<string,V> after, float rate, V? marker)
    {
        float mass = 0;
        V center = default, translation = default;
        foreach (var node in nodes)
        {
            float weight = MathF.Max(0, node.F("Mass", 1));
            mass += weight;
            center += pose[node.Name] * weight;
            translation += (after[node.Name] - before[node.Name]) * weight;
        }
        if (mass <= 0) return null;
        center /= mass;
        translation /= mass;
        V angular = default;
        float spread = 0;
        foreach (var node in nodes)
        {
            float weight = MathF.Max(0, node.F("Mass", 1));
            V r = pose[node.Name] - center;
            V delta = after[node.Name] - before[node.Name] - translation;
            angular += weight * V.Cross(r, delta);
            spread += weight * r.LengthSquared();
        }
        float radius = 1.25f * MathF.Sqrt(spread / mass);
        angular *= rate;
        if (radius < .001f || !float.IsFinite(radius + angular.Length())) return null;
        return new(marker ?? center, angular, radius, mass);
    }
}

public partial class MainView
{
    readonly Dictionary<Model, (Dictionary<string,V> pose, float rate)> liveMotion = [];
    long momentumRevision = -1;
    readonly List<Momentum> momenta = [];

    internal IEnumerable<Momentum> AngularMomenta()
    {
        if (momentumRevision == Revision) return momenta;
        momenta.Clear();
        foreach (var m in scene.Models)
        {
            var items = RenderIndex(m);
            var pose = Positions(m);
            IReadOnlyDictionary<string,V> before, after;
            float rate;
            if (liveMotion.TryGetValue(m, out var live))
            {
                before = live.pose;
                after = pose;
                rate = live.rate;
            }
            else
            {
                Dictionary<string,V> Sample(int frame)
                {
                    var sample = m.Positions(frame);
                    if (predictions.TryGetValue(m, out var cache)) cache.Read(frame, sample);
                    BlockPose(m, sample);
                    if (scene.Ground)
                        foreach (var node in items.Values)
                            if (node.Type == "Node" && sample[node.Name].Y < 0)
                                sample[node.Name] = Floor.Limit(node, sample[node.Name], Contacts(m));
                    return sample;
                }
                // Central differences also work when scrubbing backwards or jumping to a frame.
                int first = Math.Max(0, scene.Frame - 1), last = Math.Min(scene.End, scene.Frame + 1);
                before = first == scene.Frame && previewBlend == 0 ? pose : Sample(first);
                after = last == scene.Frame ? pose : Sample(last);
                rate = scene.Fps / (float)Math.Max(1, last - first);
            }
            var nodes = items.Values.Where(n => n.Type == "Node").ToArray();
            var centers = items.Values.Where(n => n.Type == "CenterOfMass").ToArray();
            if (centers.Length == 0 && Momentum.Measure(nodes, pose, before, after, rate, null) is Momentum computed)
                momenta.Add(computed);
            foreach (var marker in centers)
            {
                var children = marker.A.Where(a => a.Key.StartsWith("ChildNode")).Select(a => a.Value).ToHashSet();
                var group = nodes.Where(n => children.Contains(n.Name)).ToArray();
                if (Momentum.Measure(group.Length > 0 ? group : nodes, pose, before, after, rate, pose[marker.Name]) is Momentum result)
                    momenta.Add(result);
            }
        }
        momentumRevision = Revision;
        return momenta;
    }
}

internal partial class Viewport
{
    static readonly Pen orbitPen = new(Brush.Parse("#883556DA"), 1.2);
    static readonly IBrush spinBlue = Brush.Parse("#204BEE");

    void DrawMomentum(DrawingContext c)
    {
        foreach (var spin in ui.AngularMomenta())
        {
            V origin = spin.Center;
            float length = spin.Angular.Length();
            // Map specific angular momentum (cm²/s) to a bounded arc for different character masses.
            float strength = 1 - MathF.Exp(-length / spin.Mass / 9000);
            bool rotating = strength > .001f;
            V normal = rotating ? spin.Angular / length : -Forward;
            V u = V.Cross(normal, Up);
            if (u.LengthSquared() < .001f) u = V.Cross(normal, Right);
            u = V.Normalize(u);
            V v = V.Cross(normal, u);
            V Rim(float angle) => origin + spin.Radius * (u * MathF.Cos(angle) + v * MathF.Sin(angle));
            V previous = Rim(0);
            for (int i = 1; i <= 96; i++)
            {
                V next = Rim(MathF.Tau * i / 96);
                GroundLine(c, orbitPen, previous, next);
                previous = next;
            }
            c.DrawEllipse(spinBlue, null, P(origin), 2.6, 2.6);
            if (!rotating) continue;
            GroundLine(c, orbitPen, origin, origin + normal * spin.Radius * (1 + strength));
            float sweep = .16f + 5.3f * strength;
            double width = Math.Clamp(Scale(origin) * spin.Radius * .09, 3, 12) * strength + 1.4;
            var pen = new Pen(spinBlue, width, lineCap: PenLineCap.Round);
            // End at a legible tangent even when the ring is seen edge-on.
            const float end = MathF.PI / 2;
            int steps = (int)MathF.Ceiling(sweep * 18);
            previous = Rim(end - sweep);
            for (int i = 1; i <= steps; i++)
            {
                V next = Rim(end - sweep * (1 - (float)i / steps));
                GroundLine(c, pen, previous, next);
                previous = next;
            }
            Point tip = P(previous);
            Vector tangent = tip - P(Rim(end - .04f));
            if (tangent.Length < .001) continue;
            tangent /= tangent.Length;
            Vector side = new(-tangent.Y, tangent.X);
            Point back = tip - tangent * (width * 1.7);
            Poly(c, spinBlue, tip + tangent * width, back + side * width * 1.35, back - side * width * 1.35);
        }
    }
}
