using Avalonia.Media.Imaging;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    // A single pose evaluation supplies all selected paths, including attached and macro nodes.
    Dictionary<Element, V[]>? trails;
    int[] trailSelection = [];
    internal bool StartsTrail(int i) => i == 0 || trailSelection.Length > 0 && trailSelection[i] != trailSelection[i - 1] + 1;
    void ClearTrails() => trails = null;
    internal Dictionary<Element, V[]> Trails()
    {
        static bool VisibleNode(Element n) => n.Point && n.F("Visible", 1) != 0;
        if (trails != null && trails.Count == selected.Count(VisibleNode) && trails.Keys.All(selected.Contains)
            && interval.Count == trailSelection.Length && trailSelection.All(interval.Contains)) return trails;
        trailSelection = interval.Order().ToArray();
        trails = [];
        if (!selected.Any(VisibleNode)) return trails;
        // A range can start or end between keys. Sample the actual selected poses.
        var layers = model.Parts.Where(p => p.LastFrame >= 0).ToArray();
        if (layers.Length == 0) return trails;
        var frames = trailSelection.Length > 0 ? trailSelection : layers.SelectMany(p => p.Keys.Keys.Concat(p.Samples.Keys)).Distinct().Order().ToArray();
        foreach (var node in selected.Where(VisibleNode)) trails[node] = new V[frames.Length];
        // Ordinary tracks in a single animated source already contain their final coordinates.
        if (layers.Length == 1 && layers[0].Anchor == null &&
            trails.Keys.All(n => n.Type != "MacroNode" && layers[0].Items.Contains(n)))
        {
            Dictionary<string, V> interpolated = [];
            for (int i = 0; i < frames.Length; i++)
            {
                var points = layers[0].Stored(frames[i])?.Points;
                if (points == null)
                {
                    interpolated.Clear();
                    layers[0].Sample(frames[i], interpolated);
                    points = interpolated;
                }
                foreach (var (node, samples) in trails)
                    samples[i] = points.GetValueOrDefault(node.Name, node.Position);
            }
            return trails;
        }
        for (int i = 0; i < frames.Length; i++)
        {
            var pose = model.Positions(frames[i]);
            foreach (var (node, samples) in trails) samples[i] = pose[node.Name];
        }
        return trails;
    }
}

internal partial class Viewport
{
    WeakReference<Dictionary<Element, V[]>>? projected;
    RenderTargetBitmap? trailImage;
    Rect trailBounds;
    void ReleaseTrails() { trailImage?.Dispose(); trailImage = null; projected = null; }
    static readonly Pen trailPen = new(Brush.Parse("#3359B6"), 1);
    void DrawTrails(DrawingContext c)
    {
        var data = ui.Trails();
        if (data.Count == 0) { ReleaseTrails(); return; }
        if (projected == null || !projected.TryGetTarget(out var previous) || previous != data)
        {
            projected = new(data);
            var paths = new StreamGeometry(); var dots = new StreamGeometry();
            {
                using var lines = paths.Open();
                using var markers = dots.Open();
                // Batch geometry and thin dense markers without dropping path endpoints.
                int stride = Math.Max(1, (data.Count * data.First().Value.Length + 2499) / 2500);
                foreach (var samples in data.Values)
                {
                    if (samples.Length == 0) continue;
                    Point last = default;
                    for (int i = 0; i < samples.Length; i++)
                    {
                        var p = P(samples[i]);
                        bool start = ui.StartsTrail(i);
                        bool end = i == samples.Length - 1 || ui.StartsTrail(i + 1);
                        if (start) lines.BeginFigure(last = p, false);
                        else if (end || ((Vector)(p - last)).Length >= .6) lines.LineTo(last = p);
                        if (end) lines.EndFigure(false);
                        if ((!start && !end && i % stride != 0) || p.X < 0 || p.Y < 0 || p.X > W || p.Y > H) continue;
                        markers.BeginFigure(new(p.X - 1.6, p.Y), true);
                        markers.LineTo(new(p.X, p.Y - 1.6)); markers.LineTo(new(p.X + 1.6, p.Y));
                        markers.LineTo(new(p.X, p.Y + 1.6)); markers.EndFigure(true);
                    }
                }
            }
            // The projection is unchanged while the playhead advances. Rasterize
            // the complex stroke once and composite a single transparent layer.
            var extent = paths.Bounds.Union(dots.Bounds).Inflate(3).Intersect(new Rect(Bounds.Size));
            if (extent.Width <= 0 || extent.Height <= 0) { trailBounds = default; return; }
            int x = (int)Math.Floor(extent.Left * dpi), y = (int)Math.Floor(extent.Top * dpi);
            var size = new PixelSize((int)Math.Ceiling(extent.Right * dpi) - x, (int)Math.Ceiling(extent.Bottom * dpi) - y);
            trailBounds = new Rect(x / dpi, y / dpi, size.Width / dpi, size.Height / dpi);
            // A pan can change the image origin without changing its size.
            trailImage?.Dispose();
            trailImage = new(size, new(96 * dpi, 96 * dpi));
            using var target = trailImage.CreateDrawingContext(true);
            using var origin = target.PushTransform(Matrix.CreateTranslation(-trailBounds.X, -trailBounds.Y));
            target.DrawGeometry(null, trailPen, paths);
            target.DrawGeometry(colors[2], null, dots);
        }
        if (trailBounds.Width > 0) c.DrawImage(trailImage!, trailBounds);
    }
}
