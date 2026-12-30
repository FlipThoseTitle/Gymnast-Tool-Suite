using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;

namespace Gymnast_Tool_Suite.Views;

// Top view. Tilt is measured from +Y and heading turns from +X toward +Z.
internal readonly record struct SunDirection(double Tilt, double Heading)
{
    internal V Light
    {
        get
        {
            double t = Tilt * Math.PI / 180, h = Heading * Math.PI / 180;
            return new((float)(Math.Sin(t) * Math.Cos(h)), (float)Math.Cos(t), (float)(Math.Sin(t) * Math.Sin(h)));
        }
    }
    internal V Slope
    {
        get
        {
            var light = Light;
            return new(-light.X / light.Y, 0, -light.Z / light.Y);
        }
    }
}

public sealed class ShadowSphere : Control
{
    const int Size = 192;
    readonly int[] pixels = new int[Size * Size];
    WriteableBitmap? image;
    IPointer? drag;
    SunDirection direction;
    internal Action<SunDirection>? Changed;
    internal Action<Control>? RequestFrame;
    bool dirty;
    internal void Set(SunDirection value)
    {
        direction = value;
        dirty = true;
        if (RequestFrame != null) RequestFrame(this);
        else InvalidateVisual();
    }

    void UpdateImage()
    {
        image ??= new(new PixelSize(Size, Size), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        var light = direction.Light;
        using var buffer = image.Lock();
        for (int row = 0; row < Size; row++)
        {
            float z = 1 - (2 * row + 1f) / Size;
            for (int col = 0; col < Size; col++)
            {
                float x = (2 * col + 1f) / Size - 1;
                float y2 = 1 - x * x - z * z;
                if (y2 < 0) continue;
                float diffuse = Math.Max(0, V.Dot(light, new V(x, MathF.Sqrt(y2), z)));
                int gray = (int)(19 + 235 * diffuse);
                pixels[row * Size + col] = unchecked((int)0xff000000) | gray * 0x010101;
            }
            Marshal.Copy(pixels, row * Size, buffer.Address + row * buffer.RowBytes, Size);
        }
        dirty = false;
    }

    public override void Render(DrawingContext context)
    {
        if (dirty) UpdateImage();
        if (image == null) return;
        double r = Bounds.Width / 2;
        context.DrawImage(image, new Rect(Bounds.Size));
        context.DrawEllipse(null, new Pen(Brushes.DimGray), new Point(r, r), r, r);
        var light = direction.Light;
        var marker = new Point(r + r * light.X, r - r * light.Z);
        context.DrawEllipse(Brushes.White, new Pen(Brushes.Black, 1.5), marker, 3, 3);
    }

    void Aim(Point p)
    {
        double x = 2 * p.X / Bounds.Width - 1, z = 1 - 2 * p.Y / Bounds.Height;
        double radius = Math.Sqrt(x * x + z * z);
        double tilt = Math.Min(80, Math.Asin(Math.Min(1, radius)) * 180 / Math.PI);
        double heading = radius < .04 ? direction.Heading : (Math.Atan2(z, x) * 180 / Math.PI + 360) % 360;
        Changed?.Invoke(new(radius < .04 ? 0 : Math.Round(tilt, 1), Math.Round(heading, 1) % 360));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (drag != null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        drag = e.Pointer;
        drag.Capture(this);
        Aim(e.GetPosition(this));
        e.Handled = true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer == drag) Aim(e.GetPosition(this));
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer == drag) e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e) => drag = null;
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        image?.Dispose();
        image = null;
        base.OnDetachedFromVisualTree(e);
    }
}
