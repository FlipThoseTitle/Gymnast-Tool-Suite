using System.Diagnostics;
using Avalonia.Controls.Primitives;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    // All panes share one deadline. Input still updates the camera immediately,
    // but repeated requests before the deadline only dirty a pane once.
    const int MaxPreviewFps = 60;
    const double Period = 1000d / MaxPreviewFps;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly HashSet<Control> pendingFrames = [];
    readonly DispatcherTimer timer = new(DispatcherPriority.Render);
    PlaybackAlarm? alarm;
    bool attached, advancing, turning;
    double nextFrame, scheduled = double.PositiveInfinity;
    double started, nextSample = double.PositiveInfinity;
    int firstFrame;
    float previewBlend;
    int? scrubTarget;

    internal void Scrub(int frame)
    {
        scrubTarget = frame;
        RequestFrame(timeline);
    }

    internal void FinishScrub()
    {
        if (scrubTarget is int frame) Seek(frame);
    }

    internal bool Playing { get; private set; }

    void InitializeFrameClock()
    {
        timer.Tick += (_, _) => Advance();
        AttachedToVisualTree += (_, _) =>
        {
            attached = true;
            alarm = PlaybackAlarm.TryCreate(Advance);
            Schedule();
        };
        DetachedFromVisualTree += (_, _) =>
        {
            attached = false;
            InvalidateAuto();
            baking?.Cancel(); baking = null;
            Stop();
            timer.Stop();
            alarm?.Dispose();
            alarm = null;
            scheduled = double.PositiveInfinity;
            nextFrame = 0;
            turning = false;
            scrubTarget = null;
            pendingFrames.Clear();
        };
    }

    internal void RequestFrame(Control pane)
    {
        pendingFrames.Add(pane);
        Schedule();
    }

    readonly TextBlock speedLabel = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Brush.Parse("#145799") };
    double playbackSpeed = 1;
    double PreviewRate => Math.Min(MaxPreviewFps, scene.Fps * playbackSpeed * (scene.Smooth ? 3 : 1));

    void InitializePlaybackSpeed()
    {
        var menu = new ContextMenu();
        play.ContextMenu = menu;
        void Choose(double speed)
        {
            if (Playing)
            {
                // Keep the fractional frame and loop count when changing speed.
                double now = clock.Elapsed.TotalMilliseconds;
                started = now - (now - started) * playbackSpeed / speed;
                nextSample = now;
                Schedule();
            }
            playbackSpeed = speed;
            speedLabel.IsVisible = speed != 1;
            speedLabel.Text = $"{speed}\u00d7";
            foreach (var item in menu.Items.OfType<MenuItem>()) item.IsChecked = Equals(item.Tag,speed);
            Hints.Set(play,"Play or Pause (Space)",$"Right-click to change playback speed. Previewing at {speed}\u00d7.");
        }
        foreach (double speed in new[] { .25, .5, 1, 2 })
        {
            var item = new MenuItem { Header = $"{speed}\u00d7", Tag = speed, ToggleType = MenuItemToggleType.CheckBox };
            item.Click += (_,_) => Choose(speed);
            menu.Items.Add(item);
        }
        Choose(1);
    }

    void StartPlayback()
    {
        Playing = true;
        ResetTween();
        firstFrame = scene.Frame;
        started = clock.Elapsed.TotalMilliseconds;
        lastPhysics=started;
        lastPlaybackTick=0;
        nextSample = started + 1000d / PreviewRate;
        Schedule();
    }

    double Deadline => pendingFrames.Count != 0 || turning || Mode == PhysicsMode.Live ? nextFrame : Math.Max(nextFrame, nextSample);

    void Schedule()
    {
        if (!attached || advancing) return;
        double due = Deadline;
        if (due >= scheduled) return;
        scheduled = due;
        double remaining = due - clock.Elapsed.TotalMilliseconds;
        if (remaining <= 0)
        {
            Dispatcher.UIThread.Post(Advance, DispatcherPriority.Render);
            return;
        }
        if (alarm?.Schedule(remaining) == true) return;
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(Math.Ceiling(remaining));
        timer.Start();
    }

    void Advance()
    {
        timer.Stop();
        scheduled = double.PositiveInfinity;
        if (!attached || advancing) return;
        double now = clock.Elapsed.TotalMilliseconds;
        double due = Deadline;
        if (now < due) { Schedule(); return; }

        // Keep the phase through small timer jitter. After a missed slot, skip
        // to the current pose without queuing a burst of catch-up renders.
        const double jitterAllowance = 2;
        nextFrame = Math.Max(due, now - jitterAllowance) + Period;
        advancing = true;
        try
        {
            FinishScrub();
            if (Playing && now >= nextSample) SamplePlayback(now);
            if (Mode == PhysicsMode.Live) Simulate(now);
            turning = false;
            for (int i = 0; i < windows; i++)
            {
                if (!cameras[i].Turning) continue;
                turning |= cameras[i].AnimateTurn();
                pendingFrames.Add(cameras[i]);
            }
            foreach (var pane in pendingFrames) pane.InvalidateVisual();
            pendingFrames.Clear();
        }
        finally
        {
            advancing = false;
            Schedule();
        }
    }

    void SamplePlayback(double now)
    {
        // Only the preview clock scales. Scene and export rates stay unchanged.
        double elapsed = (now - started) * playbackSpeed;
        double rate = PreviewRate;
        long tick = (long)(elapsed * scene.Fps / 1000);
        nextSample = started + (Math.Floor((now - started) * rate / 1000) + 1) * 1000 / rate;
        if (!looping && firstFrame + tick >= scene.End)
        {
            Seek(scene.End,playback:true);
            if (Mode==PhysicsMode.Live) Simulate(started+(scene.End-firstFrame)*1000d/(scene.Fps*playbackSpeed));
            Stop();
            Inspect();
            return;
        }
        int next = (int)((firstFrame + tick) % (scene.End + 1L));
        if (next != scene.Frame) Seek(next,playback:true);
        previewBlend = 0;
        if (!scene.Smooth || next >= scene.End) return;
        float blend = (float)(Math.Floor(elapsed * scene.Fps * 3 / 1000) - tick * 3) / 3;
        if (blend <= 0) return;
        previewBlend = blend;
        // These buffers are display-only. Scrubbing, keys and export use integer frames.
        foreach (var m in scene.Models)
        {
            var current = m.Positions(next);
            var following = m.Positions(next+1);
            foreach (var layer in m.Parts)
            {
                if (layer.LastFrame < 0 || layer.HoldPreview(next)) continue;
                if (layer.SampleCurvePreview(next,blend,current)) continue;
                foreach (var n in layer.Tracks)
                    current[n.Name] = V.Lerp(current[n.Name],following[n.Name],blend);
            }
            m.FollowChildren(current);
            if (Mode == PhysicsMode.Off)
                SolvePose(m,current,sampled.GetValueOrDefault(m) ?? m.Positions());
            sampled[m] = current;
        }
        UpdateFrame();
    }
}
