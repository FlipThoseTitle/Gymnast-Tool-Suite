namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly ComboBox interpolationField = new()
    {
        Name = "InterpolationField", ItemsSource = new[] { "Step", "Linear", "Bézier", "Fixed" },
        Width = 150, Height = 24, MinHeight = 0, Padding = new(6,0),
        VerticalContentAlignment = VerticalAlignment.Center
    };
    readonly Button ragdollButton = new() { Name = "RagdollInterval" };
    bool syncingInterval;

    void InitializeIntervalControls()
    {
        ToolTip.SetShowOnDisabled(interpolationField,true);
        ToolTip.SetShowOnDisabled(ragdollButton,true);
        interpolationField.SelectionChanged += (_,_) =>
        {
            if (!syncingInterval && interpolationField.SelectedIndex >= 0)
                SetInterpolation((Interpolation)interpolationField.SelectedIndex);
        };
        // Articulated figure, with the same orange highlight as the timeline strip.
        ragdollButton.Content = new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse("M10 2A1.6 1.6 0 1 1 6.8 2A1.6 1.6 0 1 1 10 2 M1 3L4 6L8 5L12 7L15 4 M8 5L7 10L3 12L1 15 M7 10L12 11L14 15"),
            Stroke = Brush.Parse("#713800"), StrokeThickness = 1.6, Width = 17, Height = 17
        };
        ragdollButton.Click += (_,_) => SetRagdoll(!AllRagdoll());
    }

    bool AllRagdoll() => interval.Count == 0 ? part.Ragdoll.Contains(scene.Frame) : interval.All(part.Ragdoll.Contains);

    internal void SetRagdoll(bool enabled)
    {
        if (!part.Nodes.Any()) return;
        IEnumerable<int> frames = interval.Count == 0 ? [scene.Frame] : interval;
        if (!frames.Any(f => part.Ragdoll.Contains(f) != enabled)) return;
        Record();
        if (enabled)
        {
            part.Layer = true;
            part.Ragdoll.UnionWith(frames);
        }
        else part.Ragdoll.ExceptWith(frames);
        Refresh();
    }

    internal int[] InterpolationSpans()
    {
        if (part.Keys.Count < 2) return [];
        if (interval.Count == 0)
        {
            int i = part.LeftIndex(scene.Frame);
            return i >= 0 && i+1 < part.Keys.Count ? [i] : [];
        }
        // A closing key ends the selected span without changing the next one.
        int end = interval.Max();
        return interval.Where(f => f != end || !interval.Contains(f-1) || !part.Keys.ContainsKey(f))
            .Select(part.LeftIndex).Where(i => i >= 0 && i+1 < part.Keys.Count).Distinct().ToArray();
    }

    internal void SetInterpolation(Interpolation curve)
    {
        var spans = InterpolationSpans();
        if (spans.All(i => part.MatchesCurve(i,curve))) return;
        Record();
        part.SetCurves(spans,curve);
        Seek(scene.Frame);
        Refresh();
    }

    void SyncIntervalControls()
    {
        syncingInterval = true;
        try
        {
            var spans = InterpolationSpans();
            int frame = interval.Count == 0 ? scene.Frame : interval.Min();
            var curve = part.CurveAt(frame);
            bool mixed = interval.Count > 1 && spans.Any(i => !part.MatchesCurve(i,curve));
            interpolationField.IsEnabled = spans.Length > 0;
            interpolationField.PlaceholderText = mixed ? "Mixed" : "No Interpolation";
            interpolationField.SelectedIndex = mixed || spans.Length == 0 && !part.Samples.ContainsKey(frame) ? -1 : (int)curve;
            bool all = AllRagdoll();
            bool some = !all && interval.Any(part.Ragdoll.Contains);
            ragdollButton.IsEnabled = part.Nodes.Any();
            ragdollButton.Background = all ? Brushes.DarkOrange : some ? Brush.Parse("#FFE0AB") : Brushes.Transparent;
            Hints.Set(interpolationField,"Motion between keyframes",spans.Length == 0
                ? "Add two keyframes, then click between them to choose how the pose changes."
                : "Step holds the first pose. Linear moves at a steady speed. Bézier smooths the motion. Fixed lets you edit each frame separately.");
            string where = interval.Count == 0 ? "the current frame" : "the selected frames";
            Hints.Set(ragdollButton,all ? "Clear ragdoll motion" : "Set ragdoll motion",
                !ragdollButton.IsEnabled ? "Select a layer with nodes to let physics move the model."
                : all ? $"Stop using ragdoll physics on {where}."
                : (some ? "Only some frames use ragdoll motion. " : "") +
                    $"Let physics control the pose on {where}. Turn on physics to see the result.");
        }
        finally { syncingInterval = false; }
    }
}
