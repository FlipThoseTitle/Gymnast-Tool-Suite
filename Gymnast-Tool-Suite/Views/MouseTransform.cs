using System.Numerics;
using Avalonia.Interactivity;
using Vector = Avalonia.Vector;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal sealed class MouseTransform(MainView view, Viewport camera, HashSet<Element> targets, Point origin)
    {
        internal readonly Viewport Camera = camera;
        internal readonly HashSet<Element> Targets = targets;
        internal readonly V Pivot = view.Pivot(targets);
        internal readonly Point Origin = origin;
        internal Point Cursor = origin;
        internal int Axis = -1;
        internal readonly string Before = view.scene.Save();
        internal readonly SelectionState Selection = view.CaptureSelection();
        internal readonly Dictionary<Element,V> Initial = view.model.Items.Where(n => n.Point).ToDictionary(n => n,n => n.Position);

        // Transform can rebind macro weights or change block dimensions. Reuse
        // the original attributes for each preview and for exact cancellation.
        readonly Dictionary<Element,Element> saved = view.model.Items
            .Where(n => n.Point || n.Type == "Capsule" && view.selected.Contains(n))
            .ToDictionary(n => n,n => new Element { A = new(n.A), Orientation = n.Orientation, MacroOffset = n.MacroOffset });

        internal void Reset()
        {
            foreach (var (n,original) in saved)
            {
                if (n.Type == "Node" && n.Position == Initial[n]) continue;
                n.A = new(original.A);
                n.Orientation = original.Orientation;
                n.MacroOffset = original.MacroOffset;
            }
        }
    }

    internal MouseTransform? LiveTransform { get; private set; }
    internal bool Transforming => LiveTransform != null;
    Point? lastPointer;

    void InstallTransformInput(Window window)
    {
        // Keep the starting view even when the pointer crosses a pane boundary.
        window.AddHandler(PointerMovedEvent, (_, e) =>
        {
            lastPointer = e.GetPosition(this);
            if (LiveTransform is not { } t) return;
            e.Handled = true;
            t.Cursor = e.GetPosition(t.Camera);
            t.Camera.PreviewTransform(t);
        },RoutingStrategies.Tunnel);
        window.AddHandler(PointerPressedEvent, (_, e) =>
        {
            lastPointer = e.GetPosition(this);
            if (LiveTransform is not { } t) return;
            e.Handled = true;
            var buttons = e.GetCurrentPoint(this).Properties;
            if (buttons.IsRightButtonPressed) FinishTransform(false);
            else if (buttons.IsLeftButtonPressed)
            {
                t.Cursor = e.GetPosition(t.Camera);
                t.Camera.PreviewTransform(t);
                FinishTransform(true);
            }
        },RoutingStrategies.Tunnel);
        window.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (Transforming) e.Handled = true;
        },RoutingStrategies.Tunnel);
        window.Deactivated += (_,_) => FinishTransform(false);
        window.Closing += (_,_) => FinishTransform(false);
    }

    void StartTransform(string operation)
    {
        var targets = model.Vertices(selected);
        targets.RemoveWhere(n => !n.IsBlock && n.F("Fixed") != 0 && !selected.Contains(n));
        if (targets.Count == 0)
        {
            ModelHint.Text = "Select geometry to transform.";
            return;
        }
        // A single vertex stays on its pivot for rotate/scale. Still enter
        // the operation so a following X locks the axis instead of deleting it.
        var camera = cameras.Take(windows).FirstOrDefault(c => c.IsPointerOver)
            ?? cameras.Take(windows).FirstOrDefault(c => c == PreviewCamera) ?? cameras[0];
        chain.Clear();
        tool = operation;
        var origin = lastPointer is Point p ? this.TranslatePoint(p,camera) : null;
        LiveTransform = new(this,camera,targets,origin ?? camera.P(Pivot(targets)));
        camera.Focus();
        Draw();
    }

    bool TransformKey(KeyEventArgs e)
    {
        if (LiveTransform is not { } t) return false;
        e.Handled = true;
        if (!toggleKeysDown.Add(e.Key)) return true;
        if (ControlHistory.IsVisible) ShowShortcut(e);
        if (e.Key is Key.Escape or Key.Enter) FinishTransform(e.Key == Key.Enter);
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.X or Key.Y or Key.Z)
        {
            int index = e.Key == Key.X ? 0 : e.Key == Key.Y ? 1 : 2;
            t.Axis = t.Axis == index ? -1 : index;
            t.Camera.PreviewTransform(t);
        }
        return true;
    }

    void FinishTransform(bool confirm)
    {
        if (LiveTransform is not { } t) return;
        LiveTransform = null;
        tool = "Select";
        if (!confirm) t.Reset();
        bool valid = !confirm || CommitGeometry(model,t.Initial,t.Before,t.Selection);
        Refresh();
        if (!valid) ShowInvalidLink();
    }
}

internal partial class Viewport
{
    internal void PreviewTransform(MainView.MouseTransform t)
    {
        t.Reset();
        var origin = t.Pivot;
        var normal = t.Axis < 0 ? V.Zero : axes[t.Axis];
        Vector motion = t.Cursor - t.Origin;
        Vector start = t.Origin - P(origin);
        Vector end = t.Cursor - P(origin);
        if (motion.Length < .001 || ui.tool != "Move" && t.Targets.Count == 1 &&
            t.Targets.First().Type is "Node" or "MacroNode")
        {
            ui.Draw();
            return;
        }

        if (ui.tool == "Move")
        {
            var change = World(t.Cursor,origin) - World(t.Origin,origin);
            if (normal != default)
            {
                // When looking straight along the axis, use vertical movement.
                float projection = 1 - MathF.Pow(V.Dot(normal,Forward),2);
                change = normal * (projection < .001f ? -(float)motion.Y / Scale(origin) :
                    V.Dot(change,normal) / projection);
            }
            ui.model.Transform(t.Targets,p => p + change,true);
        }
        else if (ui.tool == "Rotate")
        {
            var direction = normal == default ? Forward : normal;
            float angle = start.Length < 4 ? (float)(motion.X-motion.Y)*.012f :
                (float)Math.Atan2(start.X*end.Y-start.Y*end.X,start.X*end.X+start.Y*end.Y);
            if (V.Dot(direction,Forward) < 0) angle = -angle;
            var rotation = Quaternion.CreateFromAxisAngle(direction,angle);
            foreach (var n in t.Targets.Where(n => n.IsBlock))
                n.Rotation = Quaternion.Normalize(rotation*n.Rotation);
            ui.model.Transform(t.Targets,p => origin + V.Transform(p-origin,rotation),true,ui.joint);
        }
        else
        {
            float factor = start.Length < 4 ? MathF.Exp(Math.Clamp((float)(motion.X-motion.Y)*.012f,-6,6)) :
                Math.Clamp((float)(end.Length/start.Length),.0001f,10000);
            var size = normal == default ? new V(factor) : V.One + normal*(factor-1);
            foreach (var n in t.Targets.Where(n => n.IsBlock))
                Blocks.Scale(n,Blocks.Size(n),Blocks.Rise(n),size,true);
            if (normal == default)
                foreach (var cap in ui.selected.Where(n => n.Type == "Capsule"))
                {
                    cap.Set("Radius2",cap.F("Radius2",cap.F("Radius1",3))*factor);
                    cap.Set("Radius1",cap.F("Radius1",3)*factor);
                }
            ui.model.Transform(t.Targets,p => origin + (p-origin)*size,true);
        }
        ui.Draw();
    }

    void DrawTransform(DrawingContext context)
    {
        if (ui.LiveTransform is not { } t) return;
        var centerPoint = P(t.Pivot);
        if (t.Axis >= 0)
        {
            var locked = axes[t.Axis];
            Vector line = new(V.Dot(locked,Right),-V.Dot(locked,Up));
            if (line.Length > .01)
            {
                line *= (W+H)/line.Length;
                context.DrawLine(new Pen(colors[t.Axis],1),centerPoint-line,centerPoint+line);
            }
            axisLabels[t.Axis].Draw(context,centerPoint+new Vector(7,-18));
        }
        if (t.Camera != this) return;
        if (ui.tool != "Move")
            context.DrawLine(new Pen(Brushes.DimGray,1,DashStyle.Dash),centerPoint,t.Cursor);
        context.DrawEllipse(Brushes.White,new Pen(ink,1),centerPoint,3,3);
    }
}
