using System.Threading.Tasks;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal ImportSettings ImportOptions = AnimationPreferences.Load(AnimationPreferences.FilePath);
    enum AnimationAction { Cancel, Replace, Add }
    TaskCompletionSource<(bool Accepted, Element? Node)>? pivotChoice;
    internal bool PickingPivot => pivotChoice != null;
    internal (Element Node, V Position)[] PivotNodes { get; private set; } = [];
    internal Element? HoveredPivot { get; private set; }

    async Task<AnimationAction> ChooseAnimationAction(Part? extra)
    {
        string target = extra == null ? part.Name : $"{part.Name} and {extra.Name}";
        bool empty = part.LastFrame < 0 && (extra?.LastFrame ?? -1) < 0;
        if (empty && interval.Count == 0) return AnimationAction.Replace;
        Window dialog = new()
        {
            Title = "Import Animation", Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancel = Btn("Cancel", () => dialog.Close(AnimationAction.Cancel));
        cancel.IsCancel = true;
        var add = Btn("Add to Selected Interval", () => dialog.Close(AnimationAction.Add));
        add.IsEnabled = interval.Count > 0;
        var replace = Btn(empty ? "Import" : "Replace", () => dialog.Close(AnimationAction.Replace));
        (add.IsEnabled ? add : replace).Classes.Add("active");
        dialog.Content = new StackPanel
        {
            Margin = new(20), Spacing = 14,
            Children =
            {
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = add.IsEnabled
                        ? $"Insert the clip at frame {interval.Min()} on {target}? Overlapping keys and later keys will shift forward."
                        : $"Replace keys on {target}? Select a timeline interval before importing to insert a clip."
                },
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { cancel, add, replace }
                }
            }
        };
        return await dialog.ShowDialog<AnimationAction>(Owner);
    }

    internal async Task ImportAnimation(string path)
    {
        int width = Formats.AnimationNodes(path), count = part.Nodes.Count();
        if (width < count && model.Parts.FirstOrDefault(p => p != part && p.Nodes.Count() is > 0 && p.Nodes.Count() < width) is { } smaller)
            throw new InvalidDataException($"The animation has {width} nodes and {part.Name} needs {count}. Select {smaller.Name} first, then choose Import to Model and click {part.Name}.");
        if (count == 0 || width < count)
            throw new InvalidDataException($"The animation has {width} nodes. Select a nonempty XML with at most {width} nodes. {part.Name} has {count}.");
        Part? extra = null;
        if (width > count)
        {
            Window dialog = new()
            {
                Title = "Node Count Mismatch", Width = 490, SizeToContent = SizeToContent.Height,
                CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var cancel = Btn("Cancel", () => dialog.Close(0));
            cancel.IsCancel = true;
            var choose = Btn("Import to Model", () => dialog.Close(2));
            choose.IsEnabled = Targets().Any();
            dialog.Content = new StackPanel
            {
                Margin = new(20), Spacing = 14,
                Children =
                {
                    new TextBlock
                    {
                        TextWrapping = TextWrapping.Wrap,
                        Text = $"The animation has {width} nodes. Import uses the first {count} for {part.Name} and skips {width-count}. " +
                            (choose.IsEnabled ? "Import to Model fills another XML in order and skips any surplus automatically."
                                              : "Load another XML into the scene to assign the remaining nodes.")
                    },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right,
                        Children = { cancel, Btn("Import", () => dialog.Close(1)), choose } }
                }
            };
            int mode = await dialog.ShowDialog<int>(Owner);
            if (mode == 0) return;
            if (mode == 2)
            {
                var (accepted, hit) = await PickPivot(0, remaining: width - count);
                if (!accepted || hit == null) return;
                extra = Targets().First(p => p.Items.Contains(hit));
            }
        }

        var clip = new Part { Items = part.Items };
        Part? other = extra == null ? null : new() { Items = extra.Items };
        Formats.Import(clip, path, other, width);
        var action = await ChooseAnimationAction(extra);
        if (action == AnimationAction.Cancel) return;
        var layers = new List<(Part Target, Part Clip)> { (part, clip) };
        if (extra != null) layers.Add((extra, other!));
        bool shift = false;
        int start = 0, clipLength = clip.Keys.Count;
        if (action == AnimationAction.Add)
        {
            start = interval.Min();
            var (accepted, pivot) = await PickPivot(start);
            if (!accepted) return;
            if (pivot != null)
            {
                var current = model.Positions(start);
                var incoming = clip.Keys[0].Points;
                var origin = pivot.Type == "CenterOfMass"
                    ? Model.WeightedCenter(clip.Nodes,incoming,out _) ?? current[pivot.Name]
                    : incoming[pivot.Name];
                V offset = current[pivot.Name] - origin;
                foreach (var (_, source) in layers)
                    foreach (var pose in source.Keys.Values)
                        foreach (var name in pose.Points.Keys) pose.Points[name] += offset;
            }
        }
        // Ground contact belongs to preview. Recover from the file's world coordinates.
        foreach (var (_, source) in layers) source.RecoverKeys(ImportOptions);
        if (action == AnimationAction.Add)
        {
            int span = clipLength;
            shift = layers.Any(l => l.Target.Keys.Keys.Concat(l.Target.Samples.Keys)
                .Any(f => f >= start && f < start + span));
            foreach (var (target, source) in layers)
            {
                SortedList<int, Pose> keys = [];
                foreach (var (frame, pose) in target.Keys) keys.Add(shift && frame >= start ? frame + span : frame, pose);
                foreach (var (frame, pose) in source.Keys) keys.Add(start + frame, pose);
                SortedList<int,Pose> samples = [];
                foreach (var (frame,pose) in target.Samples) samples.Add(shift && frame >= start ? frame + span : frame,pose);
                foreach (var (frame,pose) in source.Samples) samples.Add(start + frame,pose);
                source.Keys = keys;
                source.Samples = samples;
                if (source.LastFrame > 100000) throw new InvalidDataException("The inserted animation would exceed frame 100000.");
            }
        }
        var attached = layers.Where(l => l.Target.Anchor != null).Select(l => l.Target.Name).ToArray();
        if (attached.Length > 0 && !await Dialog("Detach Anchored XML",
            $"Detach {string.Join(", ", attached)} so animation keys can control its nodes?", "Detach and Import")) return;
        Record();
        foreach (var (target, source) in layers)
        {
            target.Anchor = null; target.Offsets.Clear();
            if (action == AnimationAction.Replace) target.Ragdoll.Clear();
            else if (shift) target.Ragdoll = target.Ragdoll.Select(f => f < start ? f : f + clipLength).ToHashSet();
            if (action == AnimationAction.Replace) target.Fulcrums.Clear();
            else if (shift) target.Fulcrums = target.Fulcrums.ToDictionary(p => p.Key < start ? p.Key : p.Key + clipLength,p => p.Value);
            target.Keys = source.Keys; target.Samples = source.Samples; target.Layer = true;
        }
        interval.Clear();
        if (action == AnimationAction.Add) interval.UnionWith(Enumerable.Range(start, clipLength));
        int last = scene.Models.SelectMany(m => m.Parts).Select(p => p.LastFrame).Max();
        scene.End = action == AnimationAction.Add ? Math.Max(scene.End, last) : last;
        Seek(start); Fit(); Refresh(); timeline.Follow();
    }

    internal IEnumerable<Part> Targets() => scene.Models.SelectMany(m => m.Parts)
        .Where(p => p != part && p.Nodes.Any() && !p.Name.EndsWith(".obj", StringComparison.OrdinalIgnoreCase)
            && !p.Name.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase));

    internal ChildEdit? ChildSelection { get; private set; }
    internal bool PickingSource { get; private set; }
    internal Part? HoverSource { get; private set; }

    async Task<(bool Accepted, Element? Node)> PickPivot(int start, ChildEdit? edit = null, int remaining = 0)
    {
        bool pickSource = remaining > 0;
        var root = (Grid)Content!;
        var hint = new TextBlock
        {
            Text = $"Select a Pivot Node for frame {start}   ·   Enter or click empty space to use file positions   ·   Esc to cancel\nRight-drag to orbit   ·   Shift + right-drag to pan   ·   Wheel or Ctrl + right-drag to zoom",
            Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap
        };
        string ChildrenHint() => (edit!.Count == 1 ? $"Choose child nodes for {edit.Label}" :
            $"{edit.Count} {(edit.Centers ? "Centers of Mass" : "MacroNodes")} · Gold = all, orange = some · Click orange to add to all") +
            $"  ·  {edit.Selected} selected  ·  Enter or empty space to finish  ·  Esc to cancel";
        if (edit != null) hint.Text = ChildrenHint();
        const string sourceHint = "Select another XML for the remaining nodes  ·  Esc to cancel";
        if (pickSource) hint.Text = sourceHint;
        var overlay = new Grid
        {
            Background = Brushes.Transparent, Focusable = true, Cursor = new Cursor(StandardCursorType.Cross),
            Children =
            {
                new Border
                {
                    Background = Brush.Parse("#203957"), Padding = new(12, 7), VerticalAlignment = VerticalAlignment.Top,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new(6), Child = hint
                }
            }
        };
        Grid.SetRowSpan(overlay, root.RowDefinitions.Count);
        var choice = new TaskCompletionSource<(bool Accepted, Element? Node)>();
        Viewport? Camera(PointerEventArgs e) => cameras.Take(windows)
            .FirstOrDefault(c => new Rect(c.Bounds.Size).Contains(e.GetPosition(c)));
        void Hover(Element? node)
        {
            if (HoveredPivot == node) return;
            HoveredPivot = node;
            if (pickSource)
            {
                HoverSource = node == null ? null : Targets().FirstOrDefault(p => p.Items.Contains(node));
                int capacity = HoverSource?.Nodes.Count() ?? 0;
                int tracks = Math.Min(capacity, remaining);
                string skip = remaining > capacity ? $"  ·  Skip {remaining - capacity} per frame" : "";
                hint.Text = HoverSource == null ? sourceHint : $"{HoverSource.Name}  ·  Use {tracks} of {capacity} nodes{skip}  ·  Click to import  ·  Esc to cancel";
            }
            foreach (var camera in cameras.Take(windows)) RequestFrame(camera);
        }
        Viewport? navigating = null;
        IPointer? pointer = null;
        Point last = default;
        void UpdateHover(PointerEventArgs e)
        {
            var camera = Camera(e);
            Hover(camera?.PivotAt(e.GetPosition(camera)));
        }
        overlay.PointerWheelChanged += (_, e) =>
        {
            if ((navigating ?? Camera(e)) is not { } camera) return;
            camera.ZoomWheel(e.Delta.Y);
            if (navigating == null) UpdateHover(e);
            e.Handled = true;
        };
        overlay.PointerMoved += (_, e) =>
        {
            if (navigating == null) { UpdateHover(e); return; }
            if (e.Pointer != pointer) return;
            var current = e.GetPosition(navigating);
            navigating.Navigate(current - last, e.KeyModifiers);
            last = current;
        };
        overlay.PointerExited += (_, _) => Hover(null);
        overlay.PointerPressed += (_, e) =>
        {
            if (navigating != null || Camera(e) is not { } camera) return;
            var buttons = e.GetCurrentPoint(overlay).Properties;
            e.Handled = true;
            if (buttons.IsRightButtonPressed)
            {
                Hover(null);
                navigating = camera;
                last = e.GetPosition(camera);
                pointer = e.Pointer;
                pointer.Capture(overlay);
            }
            else if (buttons.IsLeftButtonPressed)
            {
                var node = camera.PivotAt(e.GetPosition(camera));
                if (edit == null || node == null) choice.TrySetResult((true, node));
                else
                {
                    edit.Toggle(node);
                    hint.Text = ChildrenHint();
                    UpdateFrame();
                }
            }
        };
        overlay.PointerReleased += (_, e) =>
        {
            if (e.Pointer != pointer || e.InitialPressMouseButton != MouseButton.Right) return;
            e.Handled = true;
            e.Pointer.Capture(null);
            UpdateHover(e);
        };
        overlay.PointerCaptureLost += (_, _) => { navigating = null; pointer = null; };
        overlay.DetachedFromVisualTree += (_, _) => choice.TrySetResult((false, null));
        var positions = Positions(model);
        ChildSelection = edit;
        PickingSource = pickSource;
        var candidates = edit == null ? part.Nodes : model.Items.Where(n => n.Type == "Node" || edit.Centers && n.Type == "MacroNode");
        PivotNodes = pickSource ? [] : candidates.Select(node => (node, positions[node.Name])).ToArray();
        pivotChoice = choice;
        try
        {
            root.Children.Add(overlay);
            overlay.Focus();
            UpdateFrame();
            return await choice.Task;
        }
        finally
        {
            if (pointer?.Captured == overlay) pointer.Capture(null);
            ChildSelection = null;
            PickingSource = false;
            HoverSource = null;
            pivotChoice = null;
            PivotNodes = [];
            HoveredPivot = null;
            root.Children.Remove(overlay);
            cameras[0].Focus();
            UpdateFrame();
        }
    }
}

internal partial class Viewport
{
    // A temporary overlay keeps the user's display toggles and per-node visibility untouched.
    void DrawPivotNodes(DrawingContext c)
    {
        if (ui.PickingSource)
        {
            if (ui.HoverSource is { } source) DrawSourceOverlay(c, source);
            return;
        }
        var outline = new Pen(Brushes.White, 1);
        foreach (var (node, position) in ui.PivotNodes)
        {
            int uses = ui.ChildSelection?.Uses(node) ?? 0;
            var fill = uses == 0 ? Brushes.Black : uses == ui.ChildSelection!.Count ? gold : Brushes.DarkOrange;
            var point = P(position);
            c.DrawEllipse(fill, outline, point, 5, 5);
            if (uses > 0 && uses < ui.ChildSelection!.Count)
                c.DrawLine(outline, point - new Vector(3, 0), point + new Vector(3, 0));
        }
        if (ui.HoveredPivot is { } hover)
        {
            var point = P(ui.PivotNodes.First(pair => pair.Node == hover).Position);
            c.DrawEllipse(Brushes.DodgerBlue, outline, point, 6, 6);
            Label(c, hover.Name, point.X + 9, point.Y - 16, Brushes.Blue);
        }
    }

    internal Element? PivotAt(Point cursor)
    {
        if (ui.PickingSource) return SourceAt(cursor);
        Element? hit = null;
        double best = 9, depth = double.PositiveInfinity;
        foreach (var (node, point) in ui.PivotNodes)
        {
            double distance = ((Vector)(P(point) - cursor)).Length;
            double z = V.Dot(point - center, Forward);
            if (distance > best || distance == best && z >= depth) continue;
            hit = node; best = distance; depth = z;
        }
        return hit;
    }
}
