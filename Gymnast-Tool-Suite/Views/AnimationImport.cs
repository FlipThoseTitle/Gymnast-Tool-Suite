using System.Threading.Tasks;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    enum AnimationAction { Cancel, Replace, Add }
    TaskCompletionSource<(bool Accepted, Element? Node)>? pivotChoice;
    internal bool PickingPivot => pivotChoice != null;
    internal (Element Node, V Position)[] PivotNodes { get; private set; } = [];
    internal Element? HoveredPivot { get; private set; }

    async Task<AnimationAction> ChooseAnimationAction()
    {
        if (part.Keys.Count == 0 && interval.Count == 0) return AnimationAction.Replace;
        Window dialog = new()
        {
            Title = "Import animation", Width = 480, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var cancel = Btn("Cancel", () => dialog.Close(AnimationAction.Cancel));
        cancel.IsCancel = true;
        var add = Btn("Add to Selected Interval", () => dialog.Close(AnimationAction.Add));
        add.IsEnabled = interval.Count > 0;
        var replace = Btn(part.Keys.Count == 0 ? "Import" : "Replace", () => dialog.Close(AnimationAction.Replace));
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
                        ? $"Insert the clip at frame {interval.Min()} on {part.Name}? Overlapping keys and later keys will shift forward."
                        : $"Replace keys on {part.Name}? Select a timeline interval before importing to insert a clip."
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

    async Task ImportAnimation(string path)
    {
        // Parse into a separate layer so cancellation and invalid files leave undo history intact.
        var clip = new Part { Items = part.Items };
        Formats.Import(clip, path);
        var action = await ChooseAnimationAction();
        if (action == AnimationAction.Cancel) return;
        if (action == AnimationAction.Replace)
        {
            Record();
            part.Keys = clip.Keys;
            part.Layer = true;
            scene.End = scene.Models.SelectMany(m => m.Parts).SelectMany(p => p.Keys.Keys).Max();
            Seek(0); Fit(); Refresh();
            return;
        }

        int start = interval.Min();
        var (accepted, pivot) = await PickPivot(start);
        if (!accepted) return;
        if (pivot != null)
        {
            // A single translation retains the motion of the pivot over the clip.
            V offset = model.Positions(start)[pivot.Name] - clip.Keys[0].Points[pivot.Name];
            foreach (var pose in clip.Keys.Values)
                foreach (var name in pose.Points.Keys)
                    pose.Points[name] += offset;
        }
        if (!timeline.PlaceKeys(clip.Keys.Select(k => (k.Key, k.Value)).ToArray(), start, true))
            throw new InvalidDataException("The inserted animation would exceed frame 100000.");
        Fit();
    }

    async Task<(bool Accepted, Element? Node)> PickPivot(int start)
    {
        var root = (Grid)Content!;
        var hint = new TextBlock
        {
            Text = $"Select a Pivot Node for frame {start}   ·   Enter or click empty space to use file positions   ·   Esc to cancel\nRight-drag to orbit   ·   Shift + right-drag to pan   ·   Wheel or Ctrl + right-drag to zoom",
            Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap
        };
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
            foreach (var camera in cameras.Take(windows)) camera.InvalidateVisual();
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
                choice.TrySetResult((true, camera.PivotAt(e.GetPosition(camera))));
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
        PivotNodes = part.Nodes.Select(node => (node, positions[node.Name])).ToArray();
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
        var outline = new Pen(Brushes.White, 1);
        foreach (var (_, position) in ui.PivotNodes)
            c.DrawEllipse(Brushes.Black, outline, P(position), 4, 4);
        if (ui.HoveredPivot is { } hover)
        {
            var point = P(ui.PivotNodes.First(pair => pair.Node == hover).Position);
            c.DrawEllipse(Brushes.DodgerBlue, outline, point, 6, 6);
            Label(c, hover.Name, point.X + 9, point.Y - 16, Brushes.Blue);
        }
    }

    internal Element? PivotAt(Point cursor)
    {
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
