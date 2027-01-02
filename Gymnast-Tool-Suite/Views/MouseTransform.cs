using System.Numerics;
using Avalonia.Interactivity;
using Vector = Avalonia.Vector;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    internal sealed class MouseTransform(MainView view, Viewport camera, HashSet<Element> targets, Point origin, Placement? placement)
    {
        internal readonly Viewport Camera = camera;
        internal readonly HashSet<Element> Targets = targets;
        internal readonly V Pivot = view.Pivot(targets);
        internal readonly Point Origin = origin;
        internal Point Cursor = origin;
        internal int Axis = -1;
        internal bool Plane, Snap, Fine;
        internal V FaceNormal;
        internal string Input = "", Readout = "";
        internal bool Invalid;
        internal string Guidance
        {
            get
            {
                string constraint = Axis >= 0 ? (Plane ? "Exclude " : "") + "XYZ"[Axis]
                    : FaceNormal == default ? "View" : "Normal";
                string modifiers = Input.Length > 0 ? "" : (Snap ? " · Snap" : "") + (Fine ? " · Fine" : "");
                string prompt = Invalid ? "Backspace edit   Esc cancel" : "Enter confirm   Esc cancel";
                return $"{view.tool}  ·  {constraint}  ·  {Readout}{modifiers}   |   {prompt}";
            }
        }

        internal void Modifiers(KeyModifiers keys)
        {
            Snap = keys.HasFlag(KeyModifiers.Control);
            Fine = keys.HasFlag(KeyModifiers.Shift);
        }
        internal readonly Placement? Pending = placement;
        internal readonly string Before = placement?.Before ?? view.scene.Save();
        internal readonly SelectionState Selection = placement?.Selection ?? view.CaptureSelection();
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
            t.Modifiers(e.KeyModifiers);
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
                t.Modifiers(e.KeyModifiers);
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

    void StartTransform(string operation, Placement? pending = null)
    {
        var targets = pending == null ? model.Vertices(selected) : pending.Geometry.Items.Where(n => n.Point).ToHashSet();
        if (pending == null) targets.RemoveWhere(n => !n.IsBlock && n.F("Fixed") != 0 && !selected.Contains(n));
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
        if (pending != null && !camera.IsPointerOver) origin = null;
        LiveTransform = new(this,camera,targets,origin ?? camera.P(Pivot(targets)),pending);
        if (pending?.Geometry.Bridges.Length > 0 && selected.All(n => n.Type == "Triangle"))
            LiveTransform.FaceNormal = Modelling.RegionNormal(model,selected);
        camera.Focus();
        camera.PreviewTransform(LiveTransform);
    }

    void UpdatePrecision(KeyEventArgs e, bool pressed)
    {
        if (LiveTransform is not { } t) return;
        if (e.Key is Key.LeftCtrl or Key.RightCtrl) t.Snap = pressed;
        else if (e.Key is Key.LeftShift or Key.RightShift) t.Fine = pressed;
        else return;
        t.Camera.PreviewTransform(t);
    }

    bool TransformKey(KeyEventArgs e)
    {
        if (LiveTransform is not { } t) return false;
        e.Handled = true;
        if (!toggleKeysDown.Add(e.Key)) return true;
        if (ControlHistory.IsVisible) ShowShortcut(e);
        UpdatePrecision(e,true);
        if (e.Key is Key.Escape or Key.Enter) FinishTransform(e.Key == Key.Enter);
        else if (e.Key is Key.X or Key.Y or Key.Z)
        {
            int index = e.Key == Key.X ? 0 : e.Key == Key.Y ? 1 : 2;
            bool plane = tool != "Rotate" && e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            t.Axis = t.Axis == index && t.Plane == plane ? -1 : index;
            t.Plane = t.Axis >= 0 && plane;
            t.FaceNormal = default;
            t.Camera.PreviewTransform(t);
        }
        else
        {
            int digit = e.Key switch
            {
                >= Key.D0 and <= Key.D9 => e.Key-Key.D0,
                >= Key.NumPad0 and <= Key.NumPad9 => e.Key-Key.NumPad0,
                _ => -1
            };
            if (digit >= 0 && t.Input.Length < 14) t.Input += digit;
            else if (e.Key is Key.OemPeriod or Key.Decimal or Key.OemComma && !t.Input.Contains('.')) t.Input += ".";
            else if (e.Key is Key.OemMinus or Key.Subtract) t.Input = t.Input.StartsWith('-') ? t.Input[1..] : "-"+t.Input;
            else if (e.Key == Key.Back && t.Input.Length > 0) t.Input = t.Input[..^1];
            else if (e.Key == Key.C) { t.Axis = -1; t.Plane = false; t.FaceNormal = default; }
            else return true;
            t.Camera.PreviewTransform(t);
        }
        return true;
    }

    void FinishTransform(bool confirm)
    {
        if (LiveTransform is not { } t) return;
        if (confirm && t.Invalid) return;
        LiveTransform = null;
        tool = "Select";
        if (t.Pending is { } pending)
        {
            bool valid = confirm && pending.Geometry.Valid(model);
            if (valid)
            {
                if (pending.Geometry.Bases.Length > 0) pending.Geometry.FinishBases(model);
                PushUndo(t.Before,t.Selection);
            }
            else
            {
                t.Reset();
                DiscardPlacement(pending);
            }
            Refresh();
            if (confirm && !valid) ModelHint.Text = "Extrusion cancelled. Move away from the original geometry to create valid links and faces.";
            return;
        }
        if (!confirm) t.Reset();
        bool accepted = !confirm || CommitGeometry(model,t.Initial,t.Before,t.Selection);
        Refresh();
        if (!accepted) ShowInvalidLink();
    }
}

internal partial class Viewport
{
    internal void PreviewTransform(MainView.MouseTransform t)
    {
        t.Reset();
        var origin = t.Pivot;
        var normal = t.Axis < 0 ? t.FaceNormal : axes[t.Axis];
        bool typed = t.Input.Length > 0;
        bool parsed = float.TryParse(t.Input,NumberStyles.Float,CultureInfo.InvariantCulture,out float value);
        t.Invalid = typed && (!parsed || Math.Abs(value) > 1000000 ||
            ui.tool == "Scale" && (value < .0001f || value > 10000));
        t.Readout = t.Invalid ? t.Input + (ui.tool == "Scale" ? "  (scale 0.0001–10000)" : "  (enter ±1000000 max)") :
            typed ? t.Input + (ui.tool == "Rotate" ? "°" : ui.tool == "Scale" ? "×" : " units requested") :
            "X/Y/Z axis · type value or drag";
        if (t.Invalid) { ui.Draw(); return; }
        Vector motion = t.Cursor - t.Origin;
        Vector start = t.Origin - P(origin);
        Vector end = t.Cursor - P(origin);
        if (!typed && motion.Length < .001 || ui.tool != "Move" && t.Targets.Count == 1 &&
            t.Targets.First().Type is "Node" or "MacroNode")
        {
            ui.Draw();
            return;
        }

        if (ui.tool == "Move")
        {
            var change = normal == default || t.Plane ? World(t.Cursor,origin)-World(t.Origin,origin) :
                AxisDelta(origin,normal,motion);
            if (t.Plane) change -= normal*V.Dot(normal,change);
            if (typed)
            {
                var direction = !t.Plane && normal != default ? normal : change;
                if (direction.LengthSquared() < 1e-10f)
                    direction = t.Plane && normal == V.UnitX ? V.UnitY : V.UnitX;
                change = V.Normalize(direction)*value;
                if (normal == default || t.Plane) t.Readout += " · aim or choose axis";
            }
            else
            {
                if (t.Fine) change *= .1f;
                if (t.Snap)
                    change = normal != default && !t.Plane ? normal*MathF.Round(V.Dot(change,normal)) :
                        new V(MathF.Round(change.X),MathF.Round(change.Y),MathF.Round(change.Z));
                t.Readout = $"Δ {change.X:0.###}, {change.Y:0.###}, {change.Z:0.###}";
            }
            if (t.Pending == null) ui.model.Transform(t.Targets,p => p + change,true);
            else
            {
                // A copied fixed edge must move as a unit without unlocking
                // the original or propagating movement through the new links.
                foreach (var node in t.Targets) node.Position = t.Initial[node] + change;
                if (t.Targets.Any(n => n.Type == "MacroNode"))
                {
                    var pose = ui.model.Items.Where(n => n.Point).ToDictionary(n => n.Name,n => n.Position);
                    ui.model.FollowChildren(pose,t.Targets);
                }
                ui.model.Apply();
            }
        }
        else if (ui.tool == "Rotate")
        {
            var direction = normal == default ? Forward : normal;
            float angle = start.Length < 4 ? (float)(motion.X-motion.Y)*.012f :
                (float)Math.Atan2(start.X*end.Y-start.Y*end.X,start.X*end.X+start.Y*end.Y);
            if (V.Dot(direction,Forward) < 0) angle = -angle;
            if (typed) angle = value*(MathF.PI/180);
            else
            {
                if (t.Fine) angle *= .1f;
                if (t.Snap) angle = MathF.Round(angle/(MathF.PI/36))*(MathF.PI/36);
                t.Readout = $"{angle*180/MathF.PI:0.##}°";
            }
            var rotation = Quaternion.CreateFromAxisAngle(direction,angle);
            foreach (var n in t.Targets.Where(n => n.IsBlock))
                n.Rotation = Quaternion.Normalize(rotation*n.Rotation);
            ui.model.Transform(t.Targets,p => origin + V.Transform(p-origin,rotation),true,ui.joint);
        }
        else
        {
            float factor = start.Length < 4 ? MathF.Exp(Math.Clamp((float)(motion.X-motion.Y)*.012f,-6,6)) :
                Math.Clamp((float)(end.Length/start.Length),.0001f,10000);
            if (typed) factor = value;
            else
            {
                if (t.Fine) factor = 1+(factor-1)*.1f;
                if (t.Snap) factor = Math.Max(.1f,MathF.Round(factor*10)/10);
                t.Readout = $"{factor:0.####}×";
            }
            var mask = normal == default ? V.One : t.Plane ? V.One-normal : normal;
            var size = V.One + mask*(factor-1);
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
        ui.ClampEdit(ui.model,t.Initial,targets:t.Targets,direction:ui.tool == "Move" && !t.Plane ? normal : default);
        ui.Draw();
    }

    void DrawTransform(DrawingContext context)
    {
        if (ui.LiveTransform is not { } t) return;
        var centerPoint = P(t.Pivot);
        for (int i = 0; i < 3 && t.Axis >= 0; i++)
        {
            if ((i == t.Axis) == t.Plane) continue;
            var locked = axes[i];
            var line = AxisProjection(t.Pivot,locked);
            if (line.Length > .01)
            {
                line *= (W+H+Math.Abs(centerPoint.X)+Math.Abs(centerPoint.Y))/line.Length;
                context.DrawLine(new Pen(colors[i],1),centerPoint-line,centerPoint+line);
            }
            axisLabels[i].Draw(context,centerPoint+new Vector(7,-18-(t.Plane ? i*13 : 0)));
        }
        if (t.FaceNormal != default)
        {
            var direction = AxisProjection(t.Pivot,t.FaceNormal);
            if (direction.Length > .01)
            {
                direction *= (W+H)/direction.Length;
                context.DrawLine(new Pen(Brushes.SteelBlue,1),centerPoint-direction,centerPoint+direction);
            }
        }
        if (t.Camera != this) return;
        if (ui.tool != "Move")
            context.DrawLine(new Pen(Brushes.DimGray,1,DashStyle.Dash),centerPoint,t.Cursor);
    }
}
