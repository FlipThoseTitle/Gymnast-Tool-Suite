using System.Threading;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace Gymnast_Tool_Suite.Views;

// One-shot precision scheduling on Windows without changing system timer
// resolution. Other platforms and older Windows builds use DispatcherTimer.
internal sealed class PlaybackAlarm : WaitHandle
{
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint callback, nint state, bool resume);

    readonly RegisteredWaitHandle registration;
    readonly Action tick;
    bool closed;

    public static PlaybackAlarm? TryCreate(Action tick)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134)) return null;
        // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, SYNCHRONIZE | TIMER_MODIFY_STATE
        var handle = CreateWaitableTimerExW(0, 0, 2, 0x100002);
        if (!handle.IsInvalid) return new PlaybackAlarm(handle, tick);
        handle.Dispose(); return null;
    }
    PlaybackAlarm(SafeWaitHandle handle, Action callback)
    {
        SafeWaitHandle = handle;
        tick = () => { if (!closed) callback(); };
        registration = ThreadPool.RegisterWaitForSingleObject(this,
            (_, _) => Dispatcher.UIThread.Post(tick, DispatcherPriority.Render), null, Timeout.Infinite, false);
    }
    public bool Schedule(double milliseconds)
    {
        // Negative values are relative deadlines in 100 ns units.
        long due = -(long)Math.Max(1000, milliseconds * TimeSpan.TicksPerMillisecond);
        return SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false);
    }
    protected override void Dispose(bool explicitDisposing)
    {
        if (explicitDisposing && !closed) { closed = true; registration.Unregister(null); }
        base.Dispose(explicitDisposing);
    }
}
