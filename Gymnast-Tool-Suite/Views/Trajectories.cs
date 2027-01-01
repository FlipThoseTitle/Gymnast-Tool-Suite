using Avalonia.Media.Imaging;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    Model? lockedModel;
    Element[] lockedNodes = [];
    Model TrailModel => lockedModel ?? model;
    readonly Button trailLock = new()
    {
        Width = 14, Height = 14, MinHeight = 0, MinWidth = 0, Padding = new(0), BorderThickness = new(0),
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
        HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
    };

    void ShowTrailLock(bool visible)
    {
        trailLock.IsVisible = visible;
        buttons["Trajectory Path"].Padding = visible ? new Thickness(3,3,14,3) : new Thickness(3);
    }

    Button MakeTrailLock()
    {
        trailLock.Click += (_,_) =>
        {
            if (lockedModel != null) SetTrailLock(null,[]);
            else
            {
                var targets = selected.Where(n => n.Point && n.F("Visible",1) != 0).ToArray();
                if (targets.Length == 0) return;
                SetTrailLock(model,targets);
                show.Add("Trajectory Path");
            }
            Draw();
        };
        SetTrailLock(null,[]);
        return trailLock;
    }

    void SetTrailLock(Model? owner,Element[] nodes)
    {
        lockedModel = nodes.Length == 0 ? null : owner;
        lockedNodes = nodes;
        ClearTrails();
        bool locked = lockedModel != null;
        ShowTrailLock(locked || trailLock.Parent is Grid { IsPointerOver: true });
        string title = locked ? "Unlock Trajectory" : "Lock Trajectory";
        Avalonia.Automation.AutomationProperties.SetName(trailLock,title);
        Hints.Set(trailLock,title,locked ? "Show paths for the current selection." :
            "Keep the selected paths visible while selecting other elements.");
        // Keep a generous click target around the small toolbar glyph.
        trailLock.Background = Brushes.Transparent;
        var ink = Brush.Parse(locked ? "#272727" : "#606060");
        var glyph = new Canvas { Width = 14, Height = 14 };
        glyph.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(locked
                ? "M4.5 6V4A2.5 2.5 0 0 1 9.5 4V6"
                : "M4.5 6V3.5A2.5 2.5 0 0 1 9.5 3.5"),
            Stroke = ink, StrokeThickness = 1.5
        });
        glyph.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M4 6H10Q11 6 11 7V11Q11 12 10 12H4Q3 12 3 11V7Q3 6 4 6Z"),
            Fill = ink
        });
        glyph.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M6.4 9.3A1 1 0 1 1 7.6 9.3L7.9 10.6H6.1Z"),
            Fill = Brushes.White
        });
        trailLock.Content = glyph;
    }

    // A single pose evaluation supplies all selected paths, including attached and macro nodes.
    Dictionary<Element, V[]>? trails;
    int[] trailSelection = [];
    internal int[] TrailFrames { get; private set; } = [];
    internal readonly List<TrailHandle> TrailHandles = [];
    internal record TrailHandle(Element Node, Part Source, int Index, int First, int Last, bool Key);
    void AddHandles(Element node, Part source)
    {
        var frames = TrailFrames;
        for (int start=0; start<frames.Length;)
        {
            int end = start;
            while (end+1 < frames.Length && !StartsTrail(end+1)) end++;
            int first = start, last = end;
            while (first <= last && frames[first] < source.Keys.Keys[0]) first++;
            while (last >= first && frames[last] > source.Keys.Keys[^1]) last--;
            for (int i=first; i<=last; i++)
            {
                bool key = source.Keys.ContainsKey(frames[i]);
                if (key || i == first || i == last || i == (first+last)/2 && last-first >= 2)
                    TrailHandles.Add(new(node,source,i,first,last,key));
            }
            start = end+1;
        }
    }
    internal bool StartsTrail(int i) => i == 0 || trailSelection.Length > 0 && trailSelection[i] != trailSelection[i - 1] + 1;
    void ClearTrails() => trails = null;
    internal Dictionary<Element, V[]> Trails()
    {
        if (lockedModel != null && !scene.Models.Contains(lockedModel)) SetTrailLock(null,[]);
        if (lockedModel != null && lockedNodes.Any(n => !lockedModel.Items.Contains(n)))
            SetTrailLock(lockedModel,lockedNodes.Where(lockedModel.Items.Contains).ToArray());
        IEnumerable<Element> targets = lockedModel != null ? lockedNodes : selected;
        static bool VisibleNode(Element n) => n.Point && n.F("Visible", 1) != 0;
        if (trails != null && trails.Count == targets.Count(VisibleNode) && trails.Keys.All(targets.Contains)
            && interval.Count == trailSelection.Length && trailSelection.All(interval.Contains)) return trails;
        trailSelection = interval.Order().ToArray();
        trails = [];
        TrailHandles.Clear();
        if (!targets.Any(VisibleNode)) return trails;
        // A range can start or end between keys. Sample the actual selected poses.
        var layers = TrailModel.Parts.Where(p => p.LastFrame >= 0).ToArray();
        if (layers.Length == 0) return trails;
        int first = layers.Min(p => p.Keys.Count == 0 ? p.Samples.Keys[0] :
            p.Samples.Count == 0 ? p.Keys.Keys[0] : Math.Min(p.Keys.Keys[0],p.Samples.Keys[0]));
        var frames = TrailFrames = trailSelection.Length > 0 ? trailSelection :
            Enumerable.Range(first,layers.Max(p => p.LastFrame)-first+1).ToArray();
        foreach (var node in targets.Where(VisibleNode))
        {
            trails[node] = new V[frames.Length];
            var source = layers.FirstOrDefault(p => p.Items.Contains(node));
            if (source != null && source.Keys.Count > 0 && source.Anchor == null)
                AddHandles(node,source);
        }
        // Ordinary tracks in a single animated source already contain their final coordinates.
        if (layers.Length == 1 && layers[0].Anchor == null && !barriers.ContainsKey(TrailModel) &&
            trails.Keys.All(n => n.Type != "MacroNode" && layers[0].Items.Contains(n)))
        {
            for (int i = 0; i < frames.Length; i++)
            {
                var points = layers[0].Stored(frames[i])?.Points;
                points ??= TrailFrame(frames[i]);
                foreach (var (node, samples) in trails)
                    samples[i] = points.GetValueOrDefault(node.Name, node.Position);
            }
            return trails;
        }
        for (int i = 0; i < frames.Length; i++)
        {
            var pose = TrailFrame(frames[i]);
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
        var data = ui.PreviewTrails ?? ui.Trails();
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
                        markers.BeginFigure(new(p.X - 2.25, p.Y), true);
                        markers.LineTo(new(p.X, p.Y - 2.25)); markers.LineTo(new(p.X + 2.25, p.Y));
                        markers.LineTo(new(p.X, p.Y + 2.25)); markers.EndFigure(true);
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
        if (ui.HasAutoPreview)
        {
            foreach (var node in data.Keys.Where(ui.part.Items.Contains))
            {
                Point? last = null;
                for (int i=0;i<ui.TrailFrames.Length;i++)
                {
                    if (ui.PreviewPose(ui.TrailFrames[i]) is not {} pose || !pose.TryGetValue(node.Name,out var point))
                    { last=null; continue; }
                    Point next=P(point+ui.PreviewOffset);
                    if (!ui.StartsTrail(i) && last is {} prev) c.DrawLine(previewGreen,prev,next);
                    last=next;
                }
            }
        }
        bool edit = CanEditTrail;
        var active = edit ? trailGrab ?? HitTrail(mouse) : null;
        Point activeAt = default;
        foreach (var (handle,at) in HandleLayout(data))
        {
            if (!edit && !handle.Key) continue;
            var origin = P(data[handle.Node][handle.Index]);
            var p = edit ? at : origin;
            if (handle == active) activeAt = p;
            if (p != origin) c.DrawLine(trailPen,origin,p);
            if (p.X < -8 || p.Y < -8 || p.X > W+8 || p.Y > H+8) continue;
            double r = edit ? 4.5 : 3;
            c.DrawEllipse(handle.Key ? keyBlue : Brushes.White,handle.Key ? outline : hollow,p,r,r);
        }
        if (active != null)
        {
            var p = activeAt;
            c.DrawEllipse(null,hollow,p,7,7);
            var text = EditingTrail && fitGravity ? $"Gravity   F {ui.TrailFrames[active.First]}–{ui.TrailFrames[active.Last]}" :
                $"F {ui.TrailFrames[active.Index]}";
            var label = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,Typeface.Default,12,Brushes.White);
            var at = new Point(Math.Clamp(p.X+10,0,Math.Max(0,W-label.Width-8)),Math.Max(0,p.Y-24));
            c.DrawRectangle(keyBlue,null,new Rect(at,new Size(label.Width+8,label.Height+4)),3,3);
            c.DrawText(label,at+new Point(4,2));
        }
    }
}
