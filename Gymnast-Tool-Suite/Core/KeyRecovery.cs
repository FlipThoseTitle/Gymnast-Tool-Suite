namespace Gymnast_Tool_Suite.Core;

internal enum ImportMode { Original, Unbake, FullUnbake }
internal sealed record ImportSettings(ImportMode Mode = ImportMode.Unbake, int Tolerance = 15);

public partial class Part
{
    // Called on a dense clip before it is merged into the target timeline.
    internal void RecoverKeys(ImportSettings settings)
    {
        if (settings.Mode == ImportMode.Original || Keys.Count == 0) return;
        var original = Keys.Values.ToArray();
        bool full = settings.Mode == ImportMode.FullUnbake;
        Unbake();
        void Insert(int f)
        {
            Samples.Remove(f);
            Keys.Add(f,new Pose { Points = original[f].Points, Flag = 1, Curve = Interpolation.Bezier, RecoveredCurve = true });
        }
        if (full)
        {
            Samples.Clear();
            if (!Keys.ContainsKey(0)) Insert(0);
            if (!Keys.ContainsKey(original.Length-1)) Insert(original.Length-1);
            foreach (var key in Keys.Values) key.Curve = Interpolation.Bezier;
        }
        else
        {
            // Keep Fixed and None coordinates, including clips with no usable endpoints.
            // In a mixed interval only the missing Bézier frames use the curve.
            foreach (int f in Samples.Keys.Where(f => original[f].Flag == 3).ToArray())
            {
                int left = LeftIndex(f);
                if (left < 0 || left+1 >= Keys.Count) continue;
                Keys.Values[left].Curve = Interpolation.Bezier;
                Samples.Remove(f);
            }
        }
        if (Keys.Count+Samples.Count == original.Length) return;
        // The tolerance was calibrated against coordinate curves. Keep that fit
        // until the user replaces a key or explicitly sets the interval curve.
        foreach (var key in Keys.Values) key.RecoveredCurve = key.Curve == Interpolation.Bezier;
        var tracks = Nodes.Where(n => n.Type == "Node" && n.Name is not ("Camera" or "DetectorH" or "DetectorV")
            && original[0].Points.ContainsKey(n.Name)).Select(n => n.Name).ToArray();
        if (tracks.Length == 0) tracks = original[0].Points.Keys.ToArray();

        // An insertion changes the split interval and the tangents on either side.
        // Keep one candidate per interval so unrelated spans need no re-evaluation.
        SortedSet<(float NegativeError,int Frame,int Start)> queue = [];
        Dictionary<int,(float NegativeError,int Frame,int Start)> candidates = [];
        Dictionary<string,V> evaluated = [];
        void CheckSpan(int i)
        {
            int start = Keys.Keys[i], end = Keys.Keys[i+1];
            if (candidates.Remove(start,out var stale)) queue.Remove(stale);
            float worst = settings.Tolerance;
            int frame = -1;
            for (int f=start+1;f<end;f++)
            {
                if (Samples.ContainsKey(f)) continue;
                Sample(f,evaluated);
                foreach (var name in tracks)
                {
                    float error = V.Distance(evaluated[name],original[f].Points[name]);
                    if (error <= worst) continue;
                    worst = error;
                    frame = f;
                }
            }
            if (frame >= 0) queue.Add(candidates[start] = (-worst,frame,start));
        }
        for (int i=0;i+1<Keys.Count;i++) CheckSpan(i);
        while (queue.Count != 0)
        {
            int frame = queue.Min.Frame;
            Insert(frame);
            int index = Keys.IndexOfKey(frame);
            for (int i=Math.Max(0,index-2);i<=index+1 && i+1<Keys.Count;i++) CheckSpan(i);
        }
    }
}
