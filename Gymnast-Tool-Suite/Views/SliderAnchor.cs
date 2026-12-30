using System.Runtime.InteropServices;

namespace Gymnast_Tool_Suite.Views;

// Read the live position rather than queued motion events so recentering cannot
// count the same movement twice. No system-wide clipping or input hooks.
internal sealed class SliderAnchor : IDisposable
{
    IntPtr display, root;
    double x, y, scale;

    internal static SliderAnchor? TryStart(Control control, Point local)
    {
        var anchor = new SliderAnchor();
        try
        {
            if (OperatingSystem.IsLinux())
            {
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))) return null;
                anchor.display = XOpenDisplay(IntPtr.Zero);
                if (anchor.display == IntPtr.Zero) return null;
                anchor.root = XDefaultRootWindow(anchor.display);
            }
            var press = control.PointToScreen(local);
            anchor.scale = OperatingSystem.IsMacOS() ? 1 : TopLevel.GetTopLevel(control)?.RenderScaling ?? 1;
            if (anchor.Position(out anchor.x, out anchor.y) &&
                Math.Abs(anchor.x - press.X) <= 8 && Math.Abs(anchor.y - press.Y) <= 8)
                return anchor;
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
        anchor.Dispose();
        return null;
    }

    internal double TakeMovement()
    {
        if (!Position(out var px, out var py) || (px == x && py == y)) return 0;
        if (OperatingSystem.IsWindows()) SetCursorPos((int)x, (int)y);
        else if (OperatingSystem.IsMacOS()) CGWarpMouseCursorPosition(new(x, y));
        else
        {
            XWarpPointer(display, IntPtr.Zero, root, 0, 0, 0, 0, (int)x, (int)y);
            XFlush(display);
        }
        return (px - x) / scale;
    }

    bool Position(out double px, out double py)
    {
        px = py = 0;
        if (OperatingSystem.IsWindows())
        {
            if (!GetCursorPos(out var point)) return false;
            px = point.X; py = point.Y;
        }
        else if (OperatingSystem.IsMacOS())
        {
            var ev = CGEventCreate(IntPtr.Zero);
            if (ev == IntPtr.Zero) return false;
            var point = CGEventGetLocation(ev);
            CFRelease(ev);
            px = point.X; py = point.Y;
        }
        else if (display != IntPtr.Zero && XQueryPointer(display, root, out _, out _, out int rx, out int ry, out _, out _, out _) != 0)
        {
            px = rx; py = ry;
        }
        else return false;
        return true;
    }

    public void Dispose()
    {
        if (display != IntPtr.Zero) XCloseDisplay(display);
        display = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)] struct WinPoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] readonly struct MacPoint(double x, double y)
    {
        public readonly double X = x, Y = y;
    }
    const string Quartz = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    const string X11 = "libX11.so.6";
    [DllImport("user32.dll")] static extern bool GetCursorPos(out WinPoint point);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport(Quartz)] static extern IntPtr CGEventCreate(IntPtr source);
    [DllImport(Quartz)] static extern MacPoint CGEventGetLocation(IntPtr ev);
    [DllImport(Quartz)] static extern int CGWarpMouseCursorPosition(MacPoint point);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] static extern void CFRelease(IntPtr value);
    [DllImport(X11)] static extern IntPtr XOpenDisplay(IntPtr name);
    [DllImport(X11)] static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(X11)] static extern int XQueryPointer(IntPtr display, IntPtr window, out IntPtr root, out IntPtr child, out int rx, out int ry, out int wx, out int wy, out uint state);
    [DllImport(X11)] static extern int XWarpPointer(IntPtr display, IntPtr src, IntPtr dest, int x, int y, uint width, uint height, int dx, int dy);
    [DllImport(X11)] static extern int XFlush(IntPtr display);
    [DllImport(X11)] static extern int XCloseDisplay(IntPtr display);
}
