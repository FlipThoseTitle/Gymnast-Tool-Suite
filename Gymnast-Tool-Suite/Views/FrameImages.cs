using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using System.Threading;

namespace Gymnast_Tool_Suite.Views;

// The UI thread writes a frame while Avalonia can still be painting an earlier
// crop. Recycle only images that have no outstanding display operations.
internal sealed class FrameImages : IDisposable
{
    sealed class Slot(WriteableBitmap image)
    {
        internal readonly WriteableBitmap Image = image;
        // One reference belongs to the pool. A queued draw may outlive its viewport.
        int references = 1;
        internal bool Available => Volatile.Read(ref references) == 1;
        internal void Retain() => Interlocked.Increment(ref references);
        internal void Release()
        {
            if (Interlocked.Decrement(ref references) == 0) Image.Dispose();
        }
    }

    readonly List<Slot> slots = [];
    Slot? current;

    public WriteableBitmap Acquire(int width, int height)
    {
        for (int i = slots.Count - 1; i >= 0; i--)
        {
            var slot = slots[i];
            if (slot == current || !slot.Available) continue;
            if (slot.Image.PixelSize.Width >= width && slot.Image.PixelSize.Height >= height)
            {
                current = slot;
                return slot.Image;
            }
            slot.Release();
            slots.RemoveAt(i);
        }
        if (slots.Count >= 3)
        {
            slots[0].Release();
            slots.RemoveAt(0);
        }
        var size = new PixelSize((width + 63) & ~63, (height + 63) & ~63);
        current = new Slot(new WriteableBitmap(size, new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul));
        slots.Add(current);
        return current.Image;
    }

    public void Draw(DrawingContext context, Rect source, Rect destination)
    {
        if (current == null) return;
        var op = new Paint(current, source, destination);
        current.Retain();
        try { context.Custom(op); }
        catch { op.Dispose(); throw; }
        // Immediate targets execute inline and do not retain or dispose the operation.
        if (op.DrawnInline) op.Dispose();
    }

    public void Dispose()
    {
        foreach (var slot in slots) slot.Release();
        current = null;
        slots.Clear();
    }

    sealed class Paint(Slot slot, Rect source, Rect destination) : ICustomDrawOperation
    {
        readonly int writer = Environment.CurrentManagedThreadId;
        int released;
        internal bool DrawnInline;
        public Rect Bounds => destination;
        public bool HitTest(Point p) => false;
        public bool Equals(ICustomDrawOperation? other) => ReferenceEquals(this, other);
        public void Render(ImmediateDrawingContext context)
        {
            context.DrawBitmap(slot.Image, source, destination);
            DrawnInline = Environment.CurrentManagedThreadId == writer;
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) slot.Release();
        }
    }
}
