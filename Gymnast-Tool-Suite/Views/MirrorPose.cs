namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    static readonly (string Left,string Right)[] sides =
        [("_1","_2"),("_L","_R"),(".L",".R"),("Left","Right"),("left","right"),("L_","R_"),("_l","_r")];

    static string Partner(string name,Dictionary<string,V> points)
    {
        foreach (var (a,b) in sides)
        {
            string? partner = name.EndsWith(a,StringComparison.Ordinal) ? name[..^a.Length]+b :
                name.EndsWith(b,StringComparison.Ordinal) ? name[..^b.Length]+a :
                name.StartsWith(a,StringComparison.Ordinal) ? b+name[a.Length..] :
                name.StartsWith(b,StringComparison.Ordinal) ? a+name[b.Length..] : null;
            if (partner != null && points.ContainsKey(partner)) return partner;
        }
        return name;
    }

    bool MatchesPose(Pose pose) => pose.Points.Count == part.Tracks.Count()
        && part.Tracks.All(n => pose.Points.ContainsKey(n.Name));

    bool CanMirror(Pose pose)
    {
        if (pose.Points.Count != part.Tracks.Count()) return false;
        bool paired = false;
        foreach (var node in part.Tracks)
        {
            string name = node.Name;
            if (!pose.Points.ContainsKey(name)) return false;
            if (Partner(name,pose.Points) != name) paired = true;
            else if (sides.Any(pair => name.EndsWith(pair.Left,StringComparison.Ordinal) ||
                name.EndsWith(pair.Right,StringComparison.Ordinal) || name.StartsWith(pair.Left,StringComparison.Ordinal) ||
                name.StartsWith(pair.Right,StringComparison.Ordinal))) return false;
        }
        return paired;
    }

    (V Pivot,V Side) PoseBasis(Dictionary<string,V> points)
    {
        var pair = points.Keys.Where(n => Partner(n,points) != n)
            .OrderByDescending(n => n.Contains("Hip",StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(n => n.Contains("Shoulder",StringComparison.OrdinalIgnoreCase))
            .ThenBy(n => n,StringComparer.Ordinal).FirstOrDefault();
        string? root = part.TweenRoot();
        var a = pair == null ? V.Zero : points[pair];
        var b = pair == null ? V.Zero : points[Partner(pair,points)];
        var pivot = root == null ? (a+b)/2 : points.TryGetValue(root,out var origin) ? origin :
            Model.WeightedCenter(part.Nodes,points,out _) ?? (a+b)/2;
        var side = points.TryGetValue("NPelvisF",out var front) && (root != null || pair != null)
            ? V.Cross(V.UnitY,front-pivot) : a-b;
        side.Y = 0;
        return (pivot,side.LengthSquared()<1e-8f ? V.UnitX : V.Normalize(side));
    }

    static bool PoseTarget(Element node) => node.Type != "CenterOfMass" && node.Name is not ("Camera" or "DetectorH" or "DetectorV");
    bool HasPasteTarget() => selected.Count == 0 ? part.Nodes.Any(PoseTarget) :
        model.Vertices(selected).Any(n => PoseTarget(n) && part.Nodes.Contains(n));
    const string SelectionHint = "Select nodes on this layer or clear the selection.";

    internal bool HasPoseCopy => copiedPose != null;
    internal void CopyKeyPose(Pose pose) { copiedPose = pose; ResetTween(); }

    internal void PoseCommand(string command)
    {
        Stop();
        if (Mode != PhysicsMode.Off || part.Anchor != null || !part.Nodes.Any()) return;
        var current = ReadPose();
        if (tweenPreview != null)
        {
            foreach (var n in part.Tracks) current.Points[n.Name] = tweenPreview[n.Name];
        }
        if (command == "Copy Pose")
        {
            copiedPose = current;
            TweenInfo.IsVisible = false;
            SyncPosePaste(true);
            return;
        }
        var source = command == "Mirror Pose" ? current : copiedPose;
        bool mirror = command != "Paste Pose";
        if (source == null || !(mirror ? CanMirror(source) : MatchesPose(source)))
        {
            TweenTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            TweenInfo.IsVisible = true;
            TweenInfo.Text = source == null ? "Use Copy Pose first." : !mirror ? "Copy a pose from a model with matching node names." : "Use a matching rig with paired names such as _1 and _2 or _L and _R.";
            return;
        }
        var from = PoseBasis(source.Points);
        var to = PoseBasis(current.Points);
        var result = model.Positions();
        bool partial = command != "Mirror Pose" && selected.Count > 0;
        var targets = partial ? model.Vertices(selected) : part.Nodes.ToHashSet();
        targets.IntersectWith(part.Nodes);
        if (partial)
            foreach (var control in targets.ToArray())
                if (control.Type is "CenterOfMass" or "MacroNode")
                    foreach (var (key,name) in control.A)
                        if (key.StartsWith("ChildNode",StringComparison.Ordinal) &&
                            part.Nodes.FirstOrDefault(n => n.Name == name) is { } child && child.F("Fixed")==0)
                            targets.Add(child);
        targets.RemoveWhere(n => !PoseTarget(n));
        if (targets.Count == 0)
        {
            TweenTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            TweenInfo.IsVisible = true;
            TweenInfo.Text = SelectionHint;
            return;
        }
        foreach (var n in targets)
        {
            string name = mirror ? Partner(n.Name,source.Points) : n.Name;
            V d = source.Points[name]-from.Pivot;
            result[n.Name] = to.Pivot + V.UnitY*d.Y + (mirror ? -to.Side : to.Side)*V.Dot(d,from.Side)
                + V.Cross(to.Side,V.UnitY)*V.Dot(d,V.Cross(from.Side,V.UnitY));
        }
        if (partial)
            PoseConstraints.Solve(model,result,model.Positions(),scene.Ground ? Contacts(model) : null,
                barriers.GetValueOrDefault(model),editing:true,movable:targets);
        model.FollowChildren(result);
        WritePose(result);
    }
}
