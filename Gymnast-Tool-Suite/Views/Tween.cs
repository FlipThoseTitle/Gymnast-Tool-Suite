namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    Dictionary<string,V>? tweenPreview;
    internal bool PreviewingTween => tweenPreview != null;
    bool settingTween;
    int? tweenStartFrame;
    Pose? copiedPose;
    bool KeysOnly => IntervalEditing && TweenKeysOnly.IsChecked == true;
    TweenMethod Method => (TweenMethod)TweenFilter.SelectedIndex;

    void InitializeTween()
    {
        TweenAmount.ValueChanged += (_,_) => PreviewTween();
        TweenFilter.SelectionChanged += (_,_) => PreviewTween();
        TweenRelative.IsCheckedChanged += (_,_) => PreviewTween();
        TweenKeysOnly.IsCheckedChanged += (_,_) => PreviewTween();
        TweenCancel.Click += (_,_) => CancelTween();
        TweenApply.Click += (_,_) => ApplyTween();
        CopyPoseAction.Click += (_,_) => PoseCommand("Copy Pose");
        MirrorAction.Click += (_,_) => PoseCommand("Mirror Pose");
        PastePoseAction.Click += (_,_) => PoseCommand("Paste Pose");
        PasteMirrorAction.Click += (_,_) => PoseCommand("Paste Mirrored Pose");
        foreach (var control in new Control[] { TweenAmount,TweenApply,TweenRelative,TweenKeysOnly,CopyPoseAction,PastePoseAction,PasteMirrorAction,MirrorAction })
            ToolTip.SetShowOnDisabled(control,true);
        Hints.Set(TweenFilter,"Choose How to Blend","Choose how the slider changes the pose. The center keeps the pose as it is.");
        foreach (var item in TweenFilter.Items.OfType<ComboBoxItem>())
            Hints.Set(item,item.Content?.ToString() ?? "Tween",FilterHint((TweenMethod)TweenFilter.Items.IndexOf(item)));
        Hints.Set(TweenCancel,"Cancel Preview (Esc)","Restore the original pose and return the slider to zero.");
    }

    string? TweenUnavailable() =>
        Playing ? "Pause playback to edit the pose." :
        Mode != PhysicsMode.Off ? "Turn off physics in the Physics tab to edit the pose." :
        part.Anchor != null ? "Select the layer that controls this attached model." :
        !part.Nodes.Any() ? "Select a layer with nodes on the timeline." : null;

    void ResetTween()
    {
        if (settingTween) return;
        if (tweenPreview != null) { tweenPreview = null; UpdateFrame(); }
        tweenStartFrame = null;
        if (!TweenScroll.IsVisible) return;
        settingTween = true;
        TweenAmount.Value = 0;
        TweenInfo.IsVisible = false;
        string? unavailable = TweenUnavailable();
        bool editable = unavailable == null;
        TweenRelative.IsEnabled = editable && part.TweenRoot() != null;
        if (!TweenRelative.IsEnabled) TweenRelative.IsChecked = false;
        TweenKeysOnly.IsEnabled = editable && IntervalEditing;
        if (!IntervalEditing) TweenKeysOnly.IsChecked = false;
        Hints.Set(TweenKeysOnly,"Keyframes Only",unavailable ?? (IntervalEditing ?
            "Change only the selected keyframes. Fixed frames stay as they are." :
            "Select a range on the timeline and turn on Interval Edit to change just the keyframes."));
        Hints.Set(TweenRelative,"Relative",unavailable ?? (TweenRelative.IsEnabled ?
            "Blend the pose without moving the character to a different spot. If possible, keep it facing the same way." :
            "Choose a model with a center of mass or a main pivot point."));
        Hints.Set(CopyPoseAction,"Copy Pose",unavailable ?? "Copy the whole pose, including any preview. Select nodes before pasting to change just those nodes.");
        CopyPoseAction.IsEnabled = editable;
        MirrorAction.IsEnabled = editable && CanMirror(ReadPose());
        Hints.Set(MirrorAction,"Mirror Pose",unavailable ?? (MirrorAction.IsEnabled ?
            "Swap left and right and save the result as a keyframe." :
            "Match the names of left and right nodes, such as Hand_L and Hand_R."));
        SyncPosePaste(editable);
        settingTween = false;
        PreviewTween();
    }

    void CancelTween()
    {
        var start = tweenStartFrame;
        ResetTween();
        if (start.HasValue && scene.Frame != start) Seek(start.Value);
    }

    void SyncPosePaste(bool editable)
    {
        bool valid = HasPasteTarget();
        string? hint = TweenUnavailable() ?? (valid ? null : SelectionHint);
        PastePoseAction.IsEnabled = editable && valid && copiedPose != null && MatchesPose(copiedPose);
        Hints.Set(PastePoseAction,"Paste Pose",hint ?? (PastePoseAction.IsEnabled ?
            "Paste onto selected nodes and save a keyframe. Clear the selection to paste the whole pose." :
            copiedPose == null ? "Click Copy Pose first." : "Copy a pose from a model with matching node names."));
        PasteMirrorAction.IsEnabled = editable && valid && copiedPose != null && CanMirror(copiedPose);
        Hints.Set(PasteMirrorAction,"Paste Mirrored Pose",hint ?? (PasteMirrorAction.IsEnabled ?
            "Swap left and right, then paste onto selected nodes. Clear the selection to paste the whole pose." :
            copiedPose == null ? "Click Copy Pose first." : "Copy a pose from a model with matching left and right nodes."));
    }

    Pose ReadPose() => new() { Points = part.Tracks.ToDictionary(n => n.Name,n => n.Position) };

    bool Tweenable(int f) => part.Keys.Count >= 2 && f > part.Keys.Keys[0] && f < part.Keys.Keys[^1]
        && (!KeysOnly || part.Keys.ContainsKey(f));

    static string FilterHint(TweenMethod method) => method switch
    {
        TweenMethod.Smooth => "Drag left to follow the timing between keyframes. Drag right to soften a sudden change using the frames on either side.",
        TweenMethod.Inertial => "Drag right to continue the motion from the previous frame. Drag left to trace the next movement backward.",
        _ => "Drag left to move toward the previous keyframe. Drag right to move toward the next one."
    };

    void PreviewTween()
    {
        if (settingTween || !TweenScroll.IsVisible) return;
        int value = (int)Math.Round(TweenAmount.Value);
        string? unavailable = TweenUnavailable();
        bool editable = unavailable == null;
        bool validSelection = selected.Count == 0 || model.Vertices(selected).Any(part.Nodes.Contains);
        bool ready = editable && validSelection && (IntervalEditing ? interval.Any(Tweenable) : Tweenable(scene.Frame));
        string hint = unavailable ?? (!validSelection ? "Select points on this layer or clear the selection." :
            part.Keys.Count < 2 || part.Keys.Keys[^1]-part.Keys.Keys[0] < 2 ? "Add two keyframes with at least one frame between them." :
            !ready && KeysOnly ? "Select a keyframe that has another keyframe on each side." :
            !ready && IntervalEditing ? "Include frames between the first and last keyframes in your selection." :
            !ready ? "Click the timeline ruler between two keyframes." : FilterHint(Method));
        Hints.Set(TweenAmount,"Preview a Pose",hint);
        string action = !IntervalEditing ? "Set Tween Key" : KeysOnly ? "Apply to Keys" : "Apply to Interval";
        Hints.Set(TweenApply,action,!ready ? hint : value == 0 ?
            "Drag the slider to preview a change first." : !IntervalEditing ?
            "Save the whole pose on this layer as a keyframe, including points you didn’t select." :
            KeysOnly ? "Update only the selected keyframes. The first and last keys on the layer stay in place." :
            "Apply the change across the selection. Frames between keys become Fixed so you can edit them one at a time.");
        TweenAmount.IsEnabled = ready;
        TweenApply.Content = action;
        TweenApply.IsEnabled = TweenCancel.IsEnabled = ready && value != 0;
        TweenPercent.Text = $"{value:+0;-0;0}%";
        tweenPreview = null;
        if (ready && value != 0)
        {
            tweenStartFrame ??= scene.Frame;
            if (!Tweenable(scene.Frame) || IntervalEditing && !interval.Contains(scene.Frame))
            {
                // Show an affected frame even when selection began on the first key.
                double middle = (interval.Min()+interval.Max())*.5;
                int f = interval.Where(Tweenable).MinBy(n => Math.Abs(n-middle));
                settingTween = true;
                try { Seek(f); }
                finally { settingTween = false; }
            }
            tweenPreview = BlendedPose(scene.Frame,model.Positions());
        }
        else if (tweenStartFrame is { } start)
        {
            tweenStartFrame = null;
            if (scene.Frame != start) Seek(start);
        }
        UpdateFrame();
    }

    Dictionary<string,V> TweenFrame(int f)
    {
        var pose = model.Positions(f);
        if (model.Parts.Any(p => p.Interpolating(f))) SolvePose(model,pose,null);
        else BlockPose(model,pose);
        return pose;
    }

    Dictionary<string,V> BlendedPose(int frame,Dictionary<string,V> before)
    {
        string? root = TweenRelative.IsChecked == true ? part.TweenRoot() : null;
        var points = part.Tween(frame,before,TweenFrame,Method,(float)TweenAmount.Value/100,root);
        var result = new Dictionary<string,V>(before);
        var targets = model.Vertices(selected);
        targets.IntersectWith(part.Nodes);
        bool whole = selected.Count == 0;
        if (whole) targets.UnionWith(part.Nodes);
        foreach (var n in targets.ToArray())
            if (n.Type is "CenterOfMass" or "MacroNode")
                foreach (var (key,name) in n.A)
                    if (key.StartsWith("ChildNode",StringComparison.Ordinal) &&
                        part.Nodes.FirstOrDefault(x => x.Name == name) is { } child && child.F("Fixed")==0) targets.Add(child);
        foreach (var n in targets)
            if (points.TryGetValue(n.Name,out var p)) result[n.Name] = p;
        Element? pin = root != null ? part.Nodes.First(n => n.Name == root) :
            !whole && targets.Count == 1 ? targets.First() : null;
        if (root != null) result[root] = before[root];
        if (pin != null && pin.Name != root)
        {
            if (scene.Ground && Contacts(model).Contains(pin.Name))
                result[pin.Name] = result[pin.Name] with { Y = Math.Max(Floor.Height(pin),result[pin.Name].Y) };
            barriers.GetValueOrDefault(model)?.Resolve(result,before,name => name == pin.Name);
        }
        SolvePose(model,result,before,pin,editing:true);
        model.FollowChildren(result);
        return result;
    }

    void ApplyTween()
    {
        if (tweenPreview == null || !TweenApply.IsEnabled) return;
        if (!IntervalEditing) { WritePose(tweenPreview); return; }

        // Evaluate against the unchanged timeline so results never depend on edit order.
        var staged = interval.Where(Tweenable).ToDictionary(f => f,
            f => f == scene.Frame ? tweenPreview : BlendedPose(f,TweenFrame(f)));
        if (staged.Count == 0) { CancelTween(); return; }
        Record();
        if (KeysOnly)
        {
            foreach (var (frame,pose) in staged)
            {
                part.ReleaseCurveGuards(frame);
                foreach (var n in part.Nodes)
                    if (part.Keys[frame].Points.ContainsKey(n.Name)) part.Keys[frame].Points[n.Name] = pose[n.Name];
            }
        }
        else StoreMotionRange([part],staged,TweenFrame,record:false);
        Seek(scene.Frame);
        Refresh();
    }

    void WritePose(Dictionary<string,V> points)
    {
        Record();
        foreach (var n in part.Nodes)
            if (points.TryGetValue(n.Name,out var p)) n.Position = p;
        part.Key(scene.Frame);
        Seek(scene.Frame);
        Refresh();
    }
}
