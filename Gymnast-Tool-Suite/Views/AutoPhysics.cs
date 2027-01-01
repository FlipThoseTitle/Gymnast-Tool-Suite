using System.Threading;
using System.Threading.Tasks;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly Button supportButton = new(), detectButton = new();
    Part? supportPart;
    CancellationTokenSource? autoJob;
    AutoPhysicsPass? autoResult;
    AutoPhysicsPass.Options? previewScope;
    string? autoMessage;
    bool AutoOpen => previewScope != null;
    bool AutoLayer => !ModellingMode && part.Anchor == null && part.Nodes.Any();
    internal bool CanSetSupport => AutoLayer && SupportNodes().Any();
    IEnumerable<Element> SupportNodes() => selected.Where(n => n.Type=="Node" && n.F("Fixed")==0 &&
        n.Name is not ("Camera" or "DetectorH" or "DetectorV") && part.Items.Contains(n));

    static Canvas SupportIcon(bool automatic)
    {
        var icon = new Canvas { Width=20, Height=20 };
        var green = Brush.Parse("#008141");
        void Line(string path,IBrush ink,double width) =>
            icon.Children.Add(new Avalonia.Controls.Shapes.Path { Data=Geometry.Parse(path),Stroke=ink,StrokeThickness=width });
        Line("M1 17.5H19",Brushes.Black,1.6);
        if (automatic) Line("M2 10A8 8 0 0 1 17 6M17 1V7H11",Brush.Parse("#3030DB"),1.8);
        else Line("M10 1V7M6 4L10 8L14 4",Brushes.Black,1.6);
        Line("M6 12A4 4 0 1 0 14 12A4 4 0 1 0 6 12Z",green,2);
        icon.Children.Add(TransportIcon("M8.5 10.5H11.5V13.5H8.5Z"));
        return icon;
    }

    void InitializeAutoPhysics()
    {
        foreach (var b in new[]{supportButton,detectButton})
        {
            b.Classes.Add("motionTool");
            b.Content = SupportIcon(b==detectButton);
            ToolTip.SetShowOnDisabled(b,true);
            Avalonia.Automation.AutomationProperties.SetName(b,b==detectButton ? "Automatic Fulcrum Points" : "Set or Clear Fulcrum Point");
        }
        supportButton.Click += (_,_) => EditSupport(!AllSupported());
        detectButton.Click += (_,_) =>
        {
            Record();
            part.AutoFulcrums = !part.AutoFulcrums;
            Draw(); UpdateTitle();
        };
        Hints.Set(detectButton,"Automatic Fulcrum Points","Find nodes resting on the ground or a shape. Click again to turn this off. Manual points stay set.");
        Hints.Set(CorrectOption,"Physics Corrector","Hold contact points in place and adjust jumps to follow gravity.");
        Hints.Set(PathOption,"Smooth Trajectory","Smooth small bumps in the body's path.");
        Hints.Set(SpinOption,"Smooth Rotation","Soften sudden changes in how the body turns.");
        Hints.Set(FollowOption,"Secondary Motion","Select free nodes such as hands to add a little follow-through.");
        Hints.Set(AutoStrength,"Strength","With Physics Corrector on, planted nodes stay in place at any strength above zero.");
        Hints.Set(PreviewAuto,"Preview Auto Physics","Select a range or clear the selection for the whole clip. Scrub or play to compare the green pose.");
        Hints.Set(ApplyAuto,"Apply","Save the preview on this layer. Frames between keys become Fixed. Undo restores the original.");
        Hints.Set(CancelAuto,"Cancel (Esc)","Discard the preview without changing any poses.");
        Hints.Set(SeparatePreview,"Side by Side","Place the green preview beside the original. Drag it or use the arrows to move it. Apply ignores this offset.");
        Hints.Set(ResetPreview,"Reset Offset","Return the green preview to its actual position.");
        SeparatePreview.Click += (_,_) => PlacePreview();
        ResetPreview.Click += (_,_) => SetPreviewOffset(default,false);
        PreviewAuto.Click += (_,_) => OpenAutoPhysics();
        CancelAuto.Click += (_,_) => CloseAuto();
        ApplyAuto.Click += (_,_) => CommitAuto();
        AutoStrength.ValueChanged += (_,_) =>
        {
            StrengthLabel.Text = $"{AutoStrength.Value:0}%";
            UpdateAutoOptions();
        };
        foreach (var b in new[]{CorrectOption,PathOption,SpinOption,FollowOption})
            b.IsCheckedChanged += (_,_) => UpdateAutoOptions();
    }

    IEnumerable<int> SupportFrames() => interval.Count>0 ? interval : [scene.Frame];
    internal Dictionary<string,V>? ContactsAt(int frame)
    {
        if (supportPart != part || autoResult is not { } result) return null;
        int i = frame-result.First;
        return (uint)i < result.Contacts.Length ? result.Contacts[i] : null;
    }
    internal bool Supported(string name,int frame) =>
        part.Fulcrums.TryGetValue(frame,out var marks) && marks.TryGetValue(name,out var value)
            ? value : ContactsAt(frame)?.ContainsKey(name)==true;
    bool AllSupported() => SupportNodes().All(n => SupportFrames().All(f => Supported(n.Name,f)));

    internal void EditSupport(bool? set)
    {
        if (!CanSetSupport) return;
        Record();
        var nodes = SupportNodes().ToArray();
        foreach (int f in SupportFrames())
        {
            if (!part.Fulcrums.TryGetValue(f,out var marks)) part.Fulcrums[f] = marks = [];
            foreach (var n in nodes)
                if (set.HasValue) marks[n.Name] = set.Value;
                else marks.Remove(n.Name);
            if (marks.Count==0) part.Fulcrums.Remove(f);
        }
        Draw(); UpdateTitle();
    }

    internal IBrush? SupportColor(int frame)
    {
        if (part.Fulcrums.TryGetValue(frame,out var manual) && manual.ContainsValue(true)) return Brushes.SeaGreen;
        if (ContactsAt(frame)?.Count>0) return Brushes.MediumSeaGreen;
        return PreviewPose(frame)!=null ? Brushes.DarkOrange : null;
    }

    void SyncSupportButtons()
    {
        bool can = CanSetSupport;
        supportButton.IsEnabled = can;
        detectButton.IsEnabled = AutoLayer;
        detectButton.Classes.Set("active",part.AutoFulcrums);
        bool held = can && AllSupported();
        supportButton.Classes.Set("active",held);
        Hints.Set(supportButton,held ? "Clear Fulcrum Point" : "Set Fulcrum Point",
            !can ? "Select an unfixed node on the active, unanchored layer." :
            "Use selected frames or the current frame. Click again to release. Right-click the timeline to restore automatic detection.");
    }

    AutoPreviewGeometry? previewGeometry;
    (bool Capsules,bool Triangles) previewVisibility;
    internal AutoPreviewGeometry? PreviewGeometry
    {
        get
        {
            if (!HasAutoPreview) return null;
            var visible = (show.Contains("Capsule"),show.Contains("Triangle"));
            if (previewGeometry == null || previewVisibility != visible)
            {
                previewVisibility = visible;
                previewGeometry = new(model,part,visible.Item1,visible.Item2);
            }
            return previewGeometry;
        }
    }

    internal bool HasAutoPreview => autoResult?.Motion!=null && part==supportPart;
    internal Dictionary<string,V>? PreviewPose(int frame)
    {
        if (supportPart != part || previewScope is not {} scope || autoResult?.Motion is not {} motion) return null;
        int i = frame-scope.From;
        return (uint)i < motion.Length ? motion[i] : null;
    }

    void InvalidateAuto()
    {
        autoJob?.Cancel(); autoJob = null;
        ResetPreviewPlacement();
        previewScope = null; previewGeometry = null; autoResult = null; supportPart = null; autoMessage = null;
    }

    void CloseAuto()
    {
        InvalidateAuto();
        Draw();
    }

    (int From,int To) AutoRange()
    {
        int first = part.LastFrame<0 ? 0 : part.FirstFrame;
        int last = part.LastFrame;
        return interval.Count==0 ? (first,last) : (Math.Max(first,interval.Min()),Math.Min(last,interval.Max()));
    }

    string? AutoProblem()
    {
        if (!AutoLayer || part.LastFrame<=part.FirstFrame) return "Choose a character layer with at least two animated frames.";
        var (a,b)=AutoRange();
        if (b<=a || interval.Count>0 && interval.Count!=interval.Max()-interval.Min()+1)
            return "Select consecutive frames or clear the selection for the whole clip.";
        if (FollowOption.IsChecked==true && !SupportNodes().Any()) return "Select nodes for Secondary Motion.";
        if (CorrectOption.IsChecked!=true && PathOption.IsChecked!=true && SpinOption.IsChecked!=true && FollowOption.IsChecked!=true)
            return "Choose a correction to preview.";
        return null;
    }

    bool StaleAuto => supportPart!=null && (part!=supportPart ||
        previewScope is { } old && (AutoRange()!=(old.From,old.To) || AutoProblem()!=null ||
            old.Secondary && !old.Selection.SetEquals(SupportNodes().Select(n=>n.Name))));

    void SyncAutoPhysics()
    {
        if (StaleAuto) InvalidateAuto();
        if (supportPart==null && AutoLayer && part.LastFrame>=0 && (part.AutoFulcrums || part.Fulcrums.Count>0))
            CalculateAuto(null);
        SyncSupportButtons();
        PreviewAuto.IsEnabled = AutoProblem()==null;
        ApplyAuto.IsEnabled = AutoOpen && autoResult?.Motion!=null && autoResult.Conflict<0 && AutoStrength.Value>0 && autoJob==null;
        CancelAuto.IsEnabled = AutoOpen;
        PreviewPlacement.IsVisible = AutoOpen;
        SeparatePreview.IsEnabled = HasAutoPreview;
        ResetPreview.IsEnabled = PreviewOffset != default;
        var (a,b)=AutoRange();
        AutoStatus.Text = autoMessage ?? AutoProblem() ?? $"Frames {a} to {b}";
    }

    void OpenAutoPhysics()
    {
        PhysicsTab.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.Post(() => PhysicsScroll.ScrollToEnd(),DispatcherPriority.Loaded);
        if (AutoProblem()!=null) { SyncAutoPhysics(); return; }
        Stop(); FinishScrub();
        var (a,b)=AutoRange();
        if (scene.Frame<a || scene.Frame>b) { Seek(a); timeline.Follow(); }
        StartAuto(a,b);
    }

    void UpdateAutoOptions()
    {
        if (previewScope is { } scope)
        {
            if (FollowOption.IsChecked==true && !SupportNodes().Any() ||
                new[]{CorrectOption,PathOption,SpinOption,FollowOption}.All(b => b.IsChecked!=true))
                CloseAuto();
            else StartAuto(scope.From,scope.To);
        }
        else SyncAutoPhysics();
    }

    void StartAuto(int a,int b)
    {
        CalculateAuto(new(a,b,(float)AutoStrength.Value/100,CorrectOption.IsChecked==true,
            PathOption.IsChecked==true,SpinOption.IsChecked==true,FollowOption.IsChecked==true,
            SupportNodes().Select(n=>n.Name).ToHashSet()));
        Draw();
    }

    async void CalculateAuto(AutoPhysicsPass.Options? options)
    {
        autoJob?.Cancel();
        using var job = new CancellationTokenSource();
        autoJob = job;
        supportPart = part;
        previewScope = options;
        autoResult = null;
        autoMessage = options==null ? null : "Calculating motion...";
        try
        {
            await Task.Delay(90,job.Token);
            var data = scene.Save();
            int owner=scene.Models.IndexOf(model),layer=model.Parts.IndexOf(part);
            var result=await Task.Run(()=> AutoPhysicsPass.Run(data,owner,layer,options,job.Token),job.Token);
            if (job!=autoJob || part!=supportPart) return;
            previewGeometry = null;
            autoResult = result;
            if (options!=null)
            {
                bool planted = result.Contacts.Skip(options.From-result.First).Take(options.To-options.From+1).Any(c=>c.Count>0);
                autoMessage = result.Conflict>=0 ? $"Check {result.Trouble} at frame {result.Conflict}. Release a point or lower Strength." :
                    $"Green preview, frames {options.From} to {options.To}" +
                    (planted || !options.Correct ? "" : part.AutoFulcrums ?
                        "\nNo fulcrum points found. Set one manually if needed." : "\nUse the timeline to set or detect fulcrum points.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (autoJob==job) autoMessage = ex.Message; }
        finally
        {
            if (autoJob==job)
            {
                autoJob=null;
                SyncAutoPhysics(); timeline.ReleaseGrid(); UpdateFrame();
                if (AutoOpen) Dispatcher.UIThread.Post(() => PhysicsScroll.ScrollToEnd(),DispatcherPriority.Loaded);
            }
        }
    }

    void CommitAuto()
    {
        if (StaleAuto) { CloseAuto(); return; }
        if (!ApplyAuto.IsEnabled || previewScope is not {} scope || autoResult?.Motion is not {} motion ||
            part!=supportPart) return;
        Stop();
        var staged=motion.Select((pose,i)=>(pose,i)).ToDictionary(p=>p.i+scope.From,p=>p.pose);
        InvalidateAuto();
        StoreMotionRange([part],staged,TweenFrame,record:true,includeSamples:true);
        Draw();
    }
}

internal partial class Viewport
{
    static readonly Pen previewGreen = new(Brush.Parse("#B400A44D"),2);
    static readonly Pen supportRing = new(Brush.Parse("#00883E"),2);
    void DrawAutoPhysics(DrawingContext c)
    {
        int f=ui.scene.Frame;
        var pose=ui.DisplayPreview(f);
        if (pose!=null && ui.PreviewGeometry is {} geometry)
        {
            if (Show("Edges"))
                foreach (var e in geometry.Edges)
                    if (pose.TryGetValue(e["End1"],out var a) && pose.TryGetValue(e["End2"],out var b))
                        c.DrawLine(previewGreen,P(a),P(b));
            if (Show("Nodes"))
                foreach (var n in geometry.Nodes)
                    if (pose.TryGetValue(n.Name,out var p)) c.DrawEllipse(Brushes.SeaGreen,null,P(p),2,2);
        }
        var pins=ui.ContactsAt(f);
        if (pins?.Count>0 || ui.part.Fulcrums.ContainsKey(f))
        {
            var displayed = ui.Mode == MainView.PhysicsMode.Off ? null :
                models.FirstOrDefault(entry => entry.model == ui.model).positions;
            foreach (var n in ui.part.Nodes.Where(n=>ui.Supported(n.Name,f)))
            {
                var point = displayed?.GetValueOrDefault(n.Name,n.Position) ??
                    pins?.GetValueOrDefault(n.Name,n.Position) ?? n.Position;
                var p=P(point + (pose!=null ? ui.PreviewOffset : V.Zero));
                c.DrawEllipse(null,new Pen(Brushes.White,4),p,7,7);
                c.DrawEllipse(null,supportRing,p,7,7);
            }
        }
    }
}
