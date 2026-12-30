namespace Gymnast_Tool_Suite.Views;

internal partial class Viewport
{
    void DrawSourceOverlay(DrawingContext context, Part source)
    {
        BeginOverlay();
        DrawSource(ui.scene.Models.First(m => m.Parts.Contains(source)), source, true);
        picker.Present(context, new Rect(Bounds.Size));
    }

    void BeginOverlay()
    {
        picker.Begin((int)Math.Ceiling(W * dpi), (int)Math.Ceiling(H * dpi), center, Right, Up, Forward, zoom * dpi, ortho, true);
        picker.BeginBlueOverlay(145);
    }

    Element? SourceAt(Point cursor)
    {
        int r = (int)Math.Ceiling(5 * dpi);
        picker.Begin(2*r+1, 2*r+1, center, Right, Up, Forward, zoom*dpi, ortho, true);
        picker.PickRegion((int)Math.Ceiling(W*dpi), (int)Math.Ceiling(H*dpi), (int)(cursor.X*dpi), (int)(cursor.Y*dpi));
        var sources = ui.Targets().ToHashSet();
        foreach (var model in ui.scene.Models)
            foreach (var source in model.Parts.Where(sources.Contains)) DrawSource(model, source, false);
        return picker.Pick(r, r, r, null, false).Item2;
    }

    void DrawSource(Model model, Part source, bool highlight)
    {
        var index = ui.RenderIndex(model);
        var points = ui.Positions(model);
        bool figures = source.Items.Any(e => e.Type is "Triangle" or "Capsule" && e.F("Visible", 1) != 0);
        foreach (var item in source.Items)
        {
            if (item.F("Visible", 1) == 0 || highlight && figures && item.Section != "Figures") continue;
            picker.Object(model, item, false);
            if (item.Type == "Triangle" && points.TryGetValue(item["Node1"], out var a) &&
                points.TryGetValue(item["Node2"], out var b) && points.TryGetValue(item["Node3"], out var c))
                picker.Triangle(a, b, c);
            else if (item.Type == "Capsule" && index.TryGetValue(item["Edge"], out var edge) &&
                points.TryGetValue(edge["End1"], out var start) && points.TryGetValue(edge["End2"], out var end))
            {
                float radius = item.F("Radius1", 3);
                picker.Capsule(V.Lerp(start, end, item.F("Margin1")), V.Lerp(end, start, item.F("Margin2")),
                    radius, item.F("Radius2", radius));
            }
            else if (item.Point) picker.Segment(points[item.Name], points[item.Name], 4*dpi, 0);
            else if (item.Section == "Edges" && points.TryGetValue(item["End1"], out var first) &&
                points.TryGetValue(item["End2"], out var last)) picker.Segment(first, last, 1.6f*dpi, 0);
        }
    }
}
