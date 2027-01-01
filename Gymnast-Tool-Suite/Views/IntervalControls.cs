namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly ComboBox interpolationField = new()
    {
        Name = "InterpolationField", ItemsSource = Enum.GetValues<Interpolation>().Select(curve => curve.Label()).ToArray(),
        Width = 150, Height = 24, MinHeight = 0, Padding = new(6,0),
        VerticalContentAlignment = VerticalAlignment.Center
    };
    readonly Button ragdollButton = new() { Name = "RagdollInterval", Background = Brushes.Transparent };
    static readonly IBrush ragdollOrange = Brush.Parse("#E76B00");
    internal bool CanSetRagdoll => part.Nodes.Any() || part.Primitive is {} block && block.F("Fixed",1)==0;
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
            Stroke = ragdollOrange, StrokeThickness = 1.6, Width = 17, Height = 17
        };
        ragdollButton.Click += (_,_) => SetRagdoll(!AllRagdoll());
    }

    bool AllRagdoll() => interval.Count == 0 ? part.Ragdoll.Contains(scene.Frame) : interval.All(part.Ragdoll.Contains);

    internal void SetRagdoll(bool enabled)
    {
        if (!CanSetRagdoll) return;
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
            ragdollButton.IsEnabled = CanSetRagdoll;
            if (ragdollButton.Content is Avalonia.Controls.Shapes.Path icon)
                icon.Stroke = ragdollButton.IsEnabled ? ragdollOrange : Brushes.Gray;
            Hints.Set(interpolationField,"Motion between Keyframes",spans.Length == 0
                ? "Add two keyframes, then click between them to choose how the pose changes."
                : "Linear turns connected nodes at a constant rate. Bézier smooths the motion. Step holds a pose and Fixed lets you edit each frame separately.");
            string where = interval.Count == 0 ? "the current frame" : "the selected frames";
            Hints.Set(ragdollButton,all ? "Clear Ragdoll Motion" : "Set Ragdoll Motion",
                !ragdollButton.IsEnabled ? "Select a layer with nodes or turn off Fixed on a primitive."
                : all ? $"Stop using ragdoll physics on {where}."
                : (some ? "Only some frames use ragdoll motion. " : "") +
                    $"Let physics control the pose on {where}. Turn on physics to see the result.");
        }
        finally { syncingInterval = false; }
    }
}
