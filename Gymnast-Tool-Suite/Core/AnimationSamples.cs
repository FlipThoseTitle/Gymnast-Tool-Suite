using System.Text.Json.Serialization;

namespace Gymnast_Tool_Suite.Core;

public partial class Part
{
    // Imported coordinates are authoritative even for a step with root motion,
    // a mixed interval, or a clip with no surrounding keys.
    public SortedList<int, Pose> Samples { get; set; } = [];
    [JsonIgnore] internal int FirstFrame => Math.Min(Keys.Count == 0 ? int.MaxValue : Keys.Keys[0],
        Samples.Count == 0 ? int.MaxValue : Samples.Keys[0]);
    [JsonIgnore] public int LastFrame => Math.Max(Keys.Count == 0 ? -1 : Keys.Keys[^1],
        Samples.Count == 0 ? -1 : Samples.Keys[^1]);
    [JsonIgnore] internal IEnumerable<Pose> AllPoses => Keys.Values.Concat(Samples.Values);
    internal Pose? Stored(int frame) => Keys.GetValueOrDefault(frame) ?? Samples.GetValueOrDefault(frame);

    internal void Unbake()
    {
        SortedList<int,Pose> keys = [], samples = [];
        foreach (var (frame,pose) in Keys)
        {
            if (pose.Flag is not (0 or 3 or 5))
            {
                keys.Add(frame,pose);
                continue;
            }
            pose.Curve = pose.Flag switch { 3 => Interpolation.Bezier, 5 => Interpolation.Fixed, _ => Interpolation.Step };
            samples.Add(frame,pose);
            if (keys.TryGetValue(frame-1,out var left)) left.Curve = pose.Curve;
        }
        Keys = keys;
        Samples = samples;
    }

    internal Interpolation CurveAt(int frame)
    {
        if (Samples.TryGetValue(frame,out var sample)) return sample.Curve;
        int i = LeftIndex(frame);
        return i >= 0 && i+1 < Keys.Count ? Keys.Values[i].Curve : Interpolation.Step;
    }

    internal bool MatchesCurve(int i, Interpolation curve)
    {
        if (Keys.Values[i].Curve != curve) return false;
        if (Samples.Count == 0) return true;
        for (int f=Keys.Keys[i]+1;f<Keys.Keys[i+1];f++)
            if (Samples.TryGetValue(f,out var pose) && pose.Curve != curve) return false;
        return true;
    }

    internal byte ExportFlag(int frame)
    {
        if (Stored(frame) is { } pose) return pose.Flag;
        int i = LeftIndex(frame);
        if (i < 0 || i+1 >= Keys.Count) return 0;
        return Keys.Values[i].Curve switch
        {
            Interpolation.Bezier => 3,
            Interpolation.Linear or Interpolation.Fixed => 5,
            _ => 0
        };
    }

    // Exact samples always win on import. When moving a control point, apply
    // only its change to adjacent samples, leaving the original motion intact.
    internal void UpdateSamples(int frame, Pose old, Pose replacement)
    {
        if (Samples.Count == 0) return;
        int index = LeftIndex(frame);
        foreach (int direction in new[] { -1, 1 })
        {
            int neighbor = index + direction;
            bool bounded = neighbor >= 0 && neighbor < Keys.Count;
            int end = bounded ? Keys.Keys[neighbor] : direction < 0 ? Samples.Keys[0]-1 : Samples.Keys[^1]+1;
            for (int f=frame+direction; f!=end && Samples.TryGetValue(f,out var sample); f+=direction)
            {
                if (sample.Curve == Interpolation.Fixed) break;
                if (sample.Curve == Interpolation.Step && direction < 0) break;
                double t = (double)(f-frame)/(end-frame);
                float weight = !bounded || sample.Curve == Interpolation.Step ? 1 : (float)((1-t)*(1-t)*(1+2*t));
                foreach (var (name,point) in replacement.Points)
                    if (old.Points.TryGetValue(name,out var before) && before != point &&
                        sample.Points.TryGetValue(name,out var value))
                        sample.Points[name] = value + weight * (point-before);
            }
        }
    }

    // An interval edit protects the original motion just beyond its bounds.
    // Only generated guards expire when a control key is deliberately edited.
    // Authored Fixed samples and imported coordinates always survive.
    internal void ReleaseCurveGuards(int frame)
    {
        if (Samples.Count == 0 || Keys.Count == 0) return;
        int i = LeftIndex(frame);
        if (i < 0) return;
        int start = Math.Max(0,i-(Keys.Keys[i] == frame ? 2 : 1));
        int end = Math.Min(Keys.Count-1,i+2);
        for (int j = start;j < end;j++)
        {
            if ((Keys.Keys[j+1] < frame || Keys.Keys[j] > frame) &&
                Keys.Values[j].Curve != Interpolation.Bezier) continue;
            for (int f=Keys.Keys[j+1]-1;f>Keys.Keys[j];f--)
                if (Samples.TryGetValue(f,out var sample) && sample.CurveGuard) Samples.Remove(f);
        }
    }

    internal void PutKey(int frame, Pose pose)
    {
        var old = Stored(frame);
        ReleaseCurveGuards(frame);
        Samples.Remove(frame);
        Keys[frame] = pose;
        int index = Keys.IndexOfKey(frame);
        if (index > 0) Keys.Values[index-1].RecoveredCurve = false;
        if (old != null) UpdateSamples(frame,old,pose);
    }

    internal void SetCurves(int[] spans, Interpolation curve)
    {
        // Capture all evaluated samples before changing any neighboring tangents.
        var frozen = new List<(int Frame,Pose Pose)>();
        var remove = new HashSet<int>();
        foreach (int i in spans)
        {
            for (int f=Keys.Keys[i]+1; f<Keys.Keys[i+1]; f++)
            {
                if (curve == Interpolation.Fixed)
                {
                    Pose sample = new() { Curve = curve, Flag = 5, Rotation = Primitive == null ? null : RotationAt(f) };
                    Sample(f,sample.Points);
                    frozen.Add((f,sample));
                }
                else if (Samples.ContainsKey(f)) remove.Add(f);
            }
        }
        if (remove.Count > 0) Samples = new SortedList<int,Pose>(Samples.Where(x => !remove.Contains(x.Key)).ToDictionary());
        foreach (var (f,pose) in frozen) Samples[f] = pose;
        foreach (int i in spans)
        {
            var key = Keys.Values[i];
            key.Curve = curve;
            key.RecoveredCurve = false;
        }
    }

    internal void ShiftSamples(int start, int delta)
    {
        if (Samples.Count == 0) return;
        var shifted = new SortedList<int,Pose>(Samples.Count);
        foreach (var (f,pose) in Samples) shifted.Add(f < start ? f : f+delta,pose);
        Samples = shifted;
    }
}
