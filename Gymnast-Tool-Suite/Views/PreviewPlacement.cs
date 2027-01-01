using static System.Math;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    // Transient viewing state only. Apply always reads AutoPhysicsPass.Motion.
    internal V PreviewOffset { get; private set; }
    internal bool PreviewSelected { get; private set; }
    internal Viewport? PreviewCamera;
    Dictionary<string,V>? displayedSource, displayedPose;
    float displayedBlend;

    internal Dictionary<string,V>? DisplayPreview(int frame)
    {
        var raw = PreviewPose(frame);
        if (raw == null) return null;
        var next = frame == scene.Frame && previewBlend > 0 ? PreviewPose(frame+1) : null;
        float blend = next == null ? 0 : previewBlend;
        if (blend == 0 && PreviewOffset == default) return raw;
        if (raw != displayedSource || blend != displayedBlend)
        {
            displayedSource = raw;
            displayedBlend = blend;
            displayedPose ??= new(raw.Count);
            displayedPose.Clear();
            foreach (var (name,point) in raw)
                displayedPose[name] = (next == null ? point : V.Lerp(point,next[name],blend)) + PreviewOffset;
        }
        return displayedPose;
    }

    internal void SetPreviewOffset(V offset,bool select)
    {
        PreviewSelected = select;
        PreviewOffset = offset;
        displayedSource = displayedPose = null;
        ResetPreview.IsEnabled = offset != default;
        UpdateFrame();
    }

    void ResetPreviewPlacement()
    {
        PreviewSelected = false;
        PreviewOffset = default;
        displayedSource = displayedPose = null;
    }

    void PlacePreview()
    {
        if (previewScope is not {} scope || !HasAutoPreview) return;
        Stop();
        if (PreviewPose(scene.Frame)==null) { Seek(scope.From); timeline.Follow(); }
        var camera = PreviewCamera is { IsVisible:true } active && cameras.Take(windows).Contains(active) ? active : cameras[0];
        if (tool is not ("Move" or "Select")) Run("Select");
        camera.PlaceBeside();
        camera.Focus();
    }
}

internal partial class Viewport
{
    IPointer? previewPointer;
    V offsetAtPress;
    internal bool MovingPreview => previewPointer!=null;
    bool PreviewGizmo => !ui.Playing && ui.PreviewSelected && ui.tool is "Select" or "Move" &&
        ui.HasAutoPreview && ui.PreviewPose(ui.scene.Frame)!=null;

    (V Low,V High) PreviewBounds(Dictionary<string,V> pose)
    {
        V low=new(float.PositiveInfinity),high=new(float.NegativeInfinity);
        foreach (var n in ui.part.Nodes)
        {
            if (n.Name is "Camera" or "DetectorH" or "DetectorV" || !pose.TryGetValue(n.Name,out var p)) continue;
            low=V.Min(low,p); high=V.Max(high,p);
        }
        return float.IsFinite(low.X) ? (low,high) : (center,center);
    }

    V PreviewPivot()
    {
        var (low,high)=PreviewBounds(ui.DisplayPreview(ui.scene.Frame)!);
        return (low+high)*.5f;
    }

    internal void PlaceBeside()
    {
        if (ui.PreviewPose(ui.scene.Frame) is not {} pose) return;
        var (low,high)=PreviewBounds(pose);
        var original=ui.Positions(ui.model);
        var (originalLow,originalHigh)=PreviewBounds(original);
        float rightEdge=V.Dot(V.Max(originalLow*Right,originalHigh*Right),V.One);
        float leftEdge=V.Dot(V.Min(low*Right,high*Right),V.One);
        float gap=Max(32/Scale((low+high)*.5f),(high-low).Length()*.24f);
        ui.SetPreviewOffset(Right*(rightEdge-leftEdge+gap),true);
        // Keep the current zoom and framing whenever both poses already fit.
        var points = ui.part.Nodes.Where(n=>n.Name is not ("Camera" or "DetectorH" or "DetectorV"))
            .SelectMany(n=>new[]{original[n.Name],pose[n.Name]+ui.PreviewOffset}).ToList();
        if (points.Select(P).Any(p=>p.X<16 || p.X>W-16 || p.Y<16 || p.Y>H-16))
            FitPoints(points);
    }

    bool HitPreview(Point p,Dictionary<string,V> pose,AutoPreviewGeometry geometry)
    {
        if (Show("Nodes") && geometry.Nodes.Any(n=>((Vector)(P(pose[n.Name])-p)).Length<=6)) return true;
        if (Show("Edges") && geometry.Edges.Any(e=>pose.TryGetValue(e["End1"],out var a) &&
            pose.TryGetValue(e["End2"],out var b) && Distance(p,P(a),P(b))<=4)) return true;
        if (geometry.Figures.Count==0) return false;
        picking=true;
        try
        {
            depth.Begin(1,1,center,Right,Up,Forward,zoom*dpi,ortho,true);
            depth.PickRegion((int)Ceiling(W*dpi),(int)Ceiling(H*dpi),(int)(p.X*dpi),(int)(p.Y*dpi));
            DrawPose(ui.model,ui.RenderIndex(ui.model),pose,false,previewFigures:geometry.Figures);
            return depth.Pixel(0,0)!=0;
        }
        finally { picking=false; }
    }

    bool BeginPreviewMove(PointerPressedEventArgs e)
    {
        if (ui.tool is not ("Select" or "Move") || e.KeyModifiers!=KeyModifiers.None ||
            ui.DisplayPreview(ui.scene.Frame) is not {} pose || ui.PreviewGeometry is not {} geometry) return false;
        var handle=Handle(down);
        if (!PreviewGizmo && (handle.free || handle.direction!=default || handle.plane!=default)) return false;
        if (!handle.free && handle.direction==default && handle.plane==default && !HitPreview(down,pose,geometry))
        {
            if (ui.PreviewSelected)
            {
                ui.SetPreviewOffset(ui.PreviewOffset,false);
                gizmo=null; handles.Clear(); planes.Clear();
                return false;
            }
            return false;
        }
        offsetAtPress=ui.PreviewOffset;
        ui.SetPreviewOffset(offsetAtPress,true);
        axis=handle.direction;
        plane=handle.plane;
        pivot=PreviewPivot();
        previewPointer=e.Pointer;
        e.Pointer.Capture(this);
        return true;
    }

    void MovePreview(Point at)
    {
        if (!PreviewGizmo || ((Vector)(at-down)).Length<2 && ui.PreviewOffset==offsetAtPress) return;
        ui.SetPreviewOffset(offsetAtPress+MoveDelta(at),true);
    }

    V MoveDelta(Point at)
    {
        if (plane!=default) return PlaneDelta(at);
        V delta=World(at,pivot)-World(down,pivot);
        return axis==default ? delta : axis*V.Dot(axis,delta)/Max(.04f,1-MathF.Pow(V.Dot(axis,Forward),2));
    }

    internal void FinishPreviewMove(bool keep)
    {
        if (previewPointer is not {} pointer) return;
        previewPointer=null;
        if (!keep && PreviewGizmo) ui.SetPreviewOffset(offsetAtPress,true);
        axis=default;
        plane=default;
        if (pointer.Captured==this) pointer.Capture(null);
        ui.RequestFrame(this);
    }
}
