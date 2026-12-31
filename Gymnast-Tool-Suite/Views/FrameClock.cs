using System.Diagnostics;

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

    void StartPlayback()
    {
        Playing = true;
        firstFrame = scene.Frame;
        started = clock.Elapsed.TotalMilliseconds;
        nextSample = started + 1000d / Math.Min(MaxPreviewFps, scene.Fps * (scene.Smooth ? 3 : 1));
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
        // Sample the authored timeline at real time, including files above
        // 60 fps. Changing the preview rate must never retime the source.
        double elapsed = now - started;
        int rate = Math.Min(MaxPreviewFps, scene.Fps * (scene.Smooth ? 3 : 1));
        long tick = (long)(elapsed * scene.Fps / 1000);
        nextSample = started + (Math.Floor(elapsed * rate / 1000) + 1) * 1000 / rate;
        if (!looping && firstFrame + tick >= scene.End)
        {
            Seek(scene.End,playback:true);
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
                foreach (var n in layer.Tracks)
                    current[n.Name] = V.Lerp(current[n.Name],following[n.Name],blend);
            }
            m.FollowChildren(current);
            if (Mode == PhysicsMode.Off && barriers.ContainsKey(m))
                BlockPose(m,current,sampled.GetValueOrDefault(m) ?? m.Positions());
            if (scene.Ground)
            {
                var contacts = Contacts(m);
                foreach (var n in m.Items.Where(n => n.Point)) current[n.Name] = Floor.Limit(n,current[n.Name],contacts);
            }
            sampled[m] = current;
        }
        UpdateFrame();
    }
}
