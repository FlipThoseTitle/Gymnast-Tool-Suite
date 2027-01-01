using System.Numerics;
namespace Gymnast_Tool_Suite.Views;

internal sealed partial class Timeline
{
    int stretchStart, stretchEnd;
    IPointer? stretchPointer;
    readonly Dictionary<int,int> retimedKeys = [];
    static readonly IBrush stretchInk = Brush.Parse("#E6A600");

    internal bool CancelStretch(Key key)
    {
        if (key != Key.Escape) return mode == ActionMode.Stretch;
        if (!ui.Stretching && !ui.IntervalEditing) return false;
        if (mode == ActionMode.Stretch)
        {
            mode = ActionMode.None;
            stretchPointer?.Capture(null);
            stretchPointer = null;
        }
        ui.ExitMotionTools();
        return true;
    }

    bool BeginStretch(PointerPressedEventArgs e,int row,Point point)
    {
        if (!ui.Stretching) return false;
        int frame = Frame(point);
        if (ui.part != layers[row].Source || !ui.interval.Contains(frame))
        {
            ui.ExitMotionTools();
            return false;
        }
        ui.Stop();
        stretchStart = ui.interval.Min();
        stretchEnd = ui.interval.Max();
        anchor = frame;
        mode = ActionMode.Stretch;
        stretchPointer = e.Pointer;
        stretchPointer.Capture(this);
        PreviewStretch(point);
        e.Handled = true;
        return true;
    }

    int NewStart => anchor == stretchStart ? tip : stretchStart;
    int NewEnd => anchor == stretchEnd ? tip : stretchEnd;

    static double MapTime(int f,int a,int k,int b,int x,int y,int z)
    {
        if (f == k) return y;
        return f < k ? x + (double)(f-a)*(y-x)/(k-a) : y + (double)(f-k)*(z-y)/(b-k);
    }

    void PreviewStretch(Point point)
    {
        int at = Math.Clamp((int)Math.Floor((point.X-FrameStart)/Cell),0,100000);
        tip = Math.Clamp(at,anchor == stretchStart ? 0 : stretchStart+1,
            anchor == stretchEnd ? 100000 : stretchEnd-1);
        var layer = ui.part;
        bool Outside(int f) => (f < stretchStart || f > stretchEnd) && f >= NewStart && f <= NewEnd;
        blocked = layer.Keys.Keys.Any(Outside) || layer.Samples.Keys.Any(Outside) || layer.Ragdoll.Any(Outside) || layer.Fulcrums.Keys.Any(Outside);
        retimedKeys.Clear();
        foreach (int f in layer.Keys.Keys)
        {
            if (f < stretchStart || f > stretchEnd) continue;
            int mapped = (int)Math.Round(MapTime(f,stretchStart,anchor,stretchEnd,NewStart,tip,NewEnd),MidpointRounding.AwayFromZero);
            if (!retimedKeys.TryAdd(mapped,f)) blocked = true;
        }
        ui.RequestFrame(this);
    }

    void DrawStretch(DrawingContext c,double y)
    {
        int a = mode == ActionMode.Stretch ? NewStart : ui.interval.Min();
        int b = mode == ActionMode.Stretch ? NewEnd : ui.interval.Max();
        var brush = mode == ActionMode.Stretch && blocked ? Brushes.Red : stretchInk;
        double x = Boundary(a), end = Boundary(b+1);
        c.DrawRectangle(null,new Pen(brush,3),new Rect(x+1.5,y+1.5,end-x-3,RowHeight-3));
        foreach (double edge in new[] { x,end-5 })
            c.DrawRectangle(brush,null,new Rect(edge,y+5,5,RowHeight-10));
        if (mode != ActionMode.Stretch) return;
        foreach (int f in retimedKeys.Keys) c.DrawRectangle(brush,null,new Rect(Center(f)-2,y+3,4,RowHeight-6));
        string label = blocked ? "Occupied or overlapping keys" : $"{anchor} → {tip}";
        var text = Text(label,white:true);
        double tag = Math.Max(Offset+LabelWidth,Math.Min(Center(tip)+6,Offset+WidthInView-text.Width-12));
        c.DrawRectangle(blocked ? Brushes.DarkRed : Brushes.Black,null,new Rect(tag,y+4,text.Width+8,20));
        text.Draw(c,new(tag+4,y+6));
    }

    void CommitStretch()
    {
        if (blocked || tip == anchor) return;
        var layer = ui.part;
        bool Outside(int f) => f < stretchStart || f > stretchEnd;
        var keys = new SortedList<int,Pose>(layer.Keys.Where(p => Outside(p.Key)).ToDictionary());
        var samples = new SortedList<int,Pose>(layer.Samples.Where(p => Outside(p.Key)).ToDictionary());
        var ragdoll = layer.Ragdoll.Where(Outside).ToHashSet();
        var pins = layer.Fulcrums.Where(p => Outside(p.Key)).ToDictionary();
        foreach (var (destination,source) in retimedKeys) keys.Add(destination,layer.Keys[source]);

        bool preserveCurves = layer.Keys.ContainsKey(stretchStart) && layer.Keys.ContainsKey(stretchEnd) &&
            layer.Keys.ContainsKey(anchor) && !layer.Samples.Keys.Any(f => !Outside(f));
        // Resample backwards so expansion leaves no holes. Original key poses
        // win over the generated samples, including rotations on block layers.
        for (int f=NewStart;f<=NewEnd;f++)
        {
            double t = MapTime(f,NewStart,tip,NewEnd,stretchStart,anchor,stretchEnd);
            int nearest = (int)Math.Round(t);
            if (layer.Fulcrums.TryGetValue(nearest,out var contacts)) pins[f] = new(contacts);
            if (layer.Ragdoll.Contains(nearest)) ragdoll.Add(f);
            if (preserveCurves || keys.ContainsKey(f)) continue;
            int lo = (int)Math.Floor(t), hi = (int)Math.Ceiling(t);
            float u = (float)(t-lo);
            Pose pose = new() { Curve = Interpolation.Fixed,Flag = 5 };
            if (layer.Primitive != null)
                pose.Rotation = layer.CurveAt(lo) == Interpolation.Step ? layer.RotationAt(lo) :
                    Quaternion.Slerp(layer.RotationAt(lo),layer.RotationAt(hi),u);
            if (lo == hi) layer.Sample(lo,pose.Points);
            else if (layer.Samples.ContainsKey(lo) || layer.Samples.ContainsKey(hi))
            {
                Dictionary<string,V> next = [];
                layer.Sample(lo,pose.Points);
                layer.Sample(hi,next);
                foreach (string n in pose.Points.Keys.ToArray())
                    if (next.TryGetValue(n,out var v)) pose.Points[n] = V.Lerp(pose.Points[n],v,u);
            }
            else layer.Sample(lo,pose.Points,null,u);
            samples.Add(f,pose);
        }
        ui.Record();
        layer.Keys = keys;
        layer.Samples = samples;
        layer.Ragdoll = ragdoll;
        layer.Fulcrums = pins;
        int last = ui.scene.Models.SelectMany(m => m.Parts).Max(p => Math.Max(p.LastFrame,p.Ragdoll.DefaultIfEmpty(-1).Max()));
        ui.scene.End = Math.Max(last,stretchEnd == ui.scene.End ? NewEnd : ui.scene.End);
        ui.interval.Clear();
        ui.interval.UnionWith(Enumerable.Range(NewStart,NewEnd-NewStart+1));
        rangeStart = NewStart;
        ui.Seek(tip);
        ui.Refresh();
    }
}
