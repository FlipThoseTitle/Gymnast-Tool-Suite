namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly Button intervalButton = new(), stretchButton = new();
    internal bool IntervalEditing { get; private set; }
    internal bool Stretching { get; private set; }

    static Canvas MotionIcon(bool stretch)
    {
        var icon = new Canvas { Width = 20, Height = 20 };
        var ink = Brush.Parse("#171717");
        var blue = Brush.Parse("#3030DB");
        var red = Brush.Parse("#D91921");
        void Line(string data, IBrush color, double width) =>
            icon.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(data), Stroke = color, StrokeThickness = width
            });
        void Fill(string data, IBrush color) => icon.Children.Add(TransportIcon(data,color));

        if (stretch)
        {
            // Bowed frame boundaries with the timing marks behind the arrows.
            Line("M2.5 6V2.5Q10 5.5 17.5 2.5V6 M2.5 14V17.5Q10 14.5 17.5 17.5V14",ink,1.3);
            Line("M7.5 4V8 M12.5 4V8 M7.5 12V16 M12.5 12V16",Brushes.DimGray,1);
            Fill("M0 10L5 6V9H15V6L20 10L15 14V11H5V14Z",blue);
        }
        else
        {
            // Keyed motion arc over the editable time span.
            Line("M3 10Q3 3 10 3Q17 3 17 10",red,1.6);
            Fill("M1 8H5V12H1Z M15 8H19V12H15Z M10 0L13 3L10 6L7 3Z",red);
            Fill("M2 16L6 13V15H14V13L18 16L14 19V17H6V19Z",ink);
        }
        return icon;
    }

    void InitializeMotionTools()
    {
        void Tool(Button button,string name,string hint)
        {
            button.Content = MotionIcon(button == stretchButton);
            button.Classes.Add("motionTool");
            Hints.Set(button,name,hint);
            Avalonia.Automation.AutomationProperties.SetName(button,name);
            ToolTip.SetShowOnDisabled(button,true);
        }
        Tool(intervalButton,"Interval Edit",
            "Select frames on the timeline, then move, rotate or resize points to change all those frames together. Frames between keys become Fixed.");
        Tool(stretchButton,"Stretch Interval (Ctrl+T)",
            "Drag either end of a selection to change its length. Drag inside to adjust timing. Dragging between keys can make frames Fixed. Red means frames would overlap. Esc cancels.");
        intervalButton.Click += (_,_) =>
        {
            Stop();
            IntervalEditing = !IntervalEditing;
            Stretching = false;
            Draw();
        };
        stretchButton.Click += (_,_) => ToggleStretch();
    }

    internal void SaveIntervalUndo(string data) => PushUndo(data,CaptureSelection());

    internal void ExitMotionTools()
    {
        IntervalEditing = Stretching = false;
        Draw();
    }

    void ToggleStretch()
    {
        if (!stretchButton.IsEnabled) return;
        Stop();
        Stretching = !Stretching;
        IntervalEditing = false;
        Draw();
    }

    void SyncMotionTools()
    {
        bool enabled = Mode == PhysicsMode.Off && interval.Count >= 2 && part.Keys.Count > 0;
        intervalButton.IsEnabled = enabled && part.Primitive == null && part.Anchor == null &&
            interval.Min() >= part.Keys.Keys[0] && interval.Max() <= part.Keys.Keys[^1];
        stretchButton.IsEnabled = enabled && interval.Count == interval.Max()-interval.Min()+1;
        if (!intervalButton.IsEnabled) IntervalEditing = false;
        if (!stretchButton.IsEnabled) Stretching = false;
        intervalButton.Classes.Set("active",IntervalEditing);
        stretchButton.Classes.Set("active",Stretching);
    }

    internal void TransformInterval(HashSet<Element> moving,Func<V,V,V> change,bool free)
    {
        var targets = moving.Where(part.Items.Contains).ToHashSet();
        if (targets.Count == 0) { Seek(scene.Frame); return; }
        var hinge = tool == "Rotate" ? joint : null;
        var staged = new Dictionary<int,Dictionary<string,V>>();
        Dictionary<string,V> Original(int frame)
        {
            var pose = model.Positions(frame);
            if (model.Parts.Any(p => p.Interpolating(frame))) SolvePose(model,pose,null);
            else BlockPose(model,pose);
            return pose;
        }
        // Use each frame's own pivot so rotations preserve root travel.
        foreach (int f in interval.Order())
        {
            var original = Original(f);
            foreach (var n in model.Items.Where(n => n.Point)) n.Position = original[n.Name];
            var before = model.Items.Where(n => n.Point).ToDictionary(n => n,n => n.Position);
            V center = Pivot(targets);
            model.Transform(targets,p => change(p,center),free,hinge,bindMacros:false);
            if (free) ClampEdit(model,before);
            else ConstrainEdit(model,before,hinge);
            staged[f] = model.Positions();
        }
        StoreMotionRange([part],staged,Original,record:false);
        Seek(scene.Frame);
    }
}
