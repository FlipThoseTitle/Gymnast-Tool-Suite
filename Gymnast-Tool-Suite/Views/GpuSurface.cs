using System.Runtime.InteropServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Gymnast_Tool_Suite.Views;

// Private Windows GL context. It never changes the pixel format on Avalonia's HWND.
// Render to a multisampled FBO and resolve once into the UI's BGRA surface.
internal sealed partial class GpuSurface : IDisposable
{
    const uint Framebuffer = 0x8D40, Renderbuffer = 0x8D41, Color = 0x8CE0, DepthStencil = 0x821A;
    const uint ColorBit = 0x4000, DepthBit = 0x100, StencilBit = 0x400, Buffer = 0x8892;
    const uint Stencil = 0x0B90, DepthTest = 0x0B71, Blend = 0x0BE2;
    nint window, dc, context, oldContext, oldDc;
    uint draw, resolve, color, depth, output;
    int width, height, reference, count;
    float scale, focal;
    bool ortho, mask, dirty;
    WriteableBitmap? bitmap;
    public string Renderer { get; private set; } = "";
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Vertex(V Point, uint Rgba);
    Vertex[] vertices = new Vertex[65536];
    readonly Dictionary<int, (uint buffer, int count)> cache = [];
    long cachedBytes;
    delegate void Generate(int n, out uint id);
    delegate void Bind(uint target, uint id);
    delegate void Storage(uint target, int samples, uint format, int width, int height);
    delegate void Attach(uint target, uint slot, uint kind, uint id);
    delegate uint Check(uint target);
    delegate void Blit(int x, int y, int w, int h, int x2, int y2, int w2, int h2, uint bits, uint filter);
    delegate void Upload(uint target, nint bytes, nint data, uint usage);
    delegate void Delete(int n, ref uint id);
    Generate genFbo = null!, genRbo = null!, genBuffer = null!;
    Bind bindFbo = null!, bindRbo = null!, bindBuffer = null!;
    Storage storage = null!;
    Attach attach = null!;
    Check check = null!;
    Blit blit = null!;
    Upload upload = null!;
    Delete deleteBuffer = null!;
    static T Load<T>(string name) where T : Delegate
    {
        var address = wglGetProcAddress(name);
        if (address is 0 or 1 or 2 or 3 or -1) throw new NotSupportedException(name);
        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }
    public void Initialize()
    {
        window = CreateWindowExW(0, "STATIC", "", unchecked((int)0x80000000), 0, 0, 1, 1, 0, 0, 0, 0);
        if (window == 0) throw new InvalidOperationException("No GL window");
        dc = GetDC(window);
        // PIXELFORMATDESCRIPTOR: draw to window, OpenGL, RGBA, 32-bit color.
        byte[] format = new byte[40]; format[0] = 40; format[2] = 1; format[4] = 36; format[9] = 32;
        int index = ChoosePixelFormat(dc, format);
        if (index == 0 || !SetPixelFormat(dc, index, format)) throw new NotSupportedException("Pixel format");
        context = wglCreateContext(dc);
        if (context == 0) throw new NotSupportedException("No GL context");
        Enter();
        try
        {
            Renderer = Marshal.PtrToStringAnsi(glGetString(0x1F01)) ?? "";
            if (Renderer.Length == 0 || Renderer.Contains("GDI Generic") || Renderer.Contains("llvmpipe")) throw new NotSupportedException(Renderer);
            genFbo = Load<Generate>("glGenFramebuffers"); genRbo = Load<Generate>("glGenRenderbuffers");
            bindFbo = Load<Bind>("glBindFramebuffer"); bindRbo = Load<Bind>("glBindRenderbuffer");
            storage = Load<Storage>("glRenderbufferStorageMultisample"); attach = Load<Attach>("glFramebufferRenderbuffer");
            check = Load<Check>("glCheckFramebufferStatus"); blit = Load<Blit>("glBlitFramebuffer");
            genBuffer = Load<Generate>("glGenBuffers"); bindBuffer = Load<Bind>("glBindBuffer");
            upload = Load<Upload>("glBufferData"); deleteBuffer = Load<Delete>("glDeleteBuffers");
            genFbo(1, out draw); genFbo(1, out resolve);
            genRbo(1, out color); genRbo(1, out depth); genRbo(1, out output);
            glEnableClientState(0x8074);
            glBlendFunc(1, 0x0303); // premultiplied source-over
            glStencilOp(0x1E00, 0x1E00, 0x1E01);
        }
        finally { Leave(); }
    }
    public void Enter()
    {
        oldDc = wglGetCurrentDC(); oldContext = wglGetCurrentContext();
        if (!wglMakeCurrent(dc, context)) throw new InvalidOperationException("Cannot activate GL");
    }
    public void Leave() => wglMakeCurrent(oldDc, oldContext);
    public void Dispose()
    {
        bitmap?.Dispose(); bitmap = null;
        if (context != 0) wglDeleteContext(context);
        if (dc != 0) ReleaseDC(window, dc);
        if (window != 0) DestroyWindow(window);
        context = dc = window = 0;
    }
    void Allocate(uint id, uint slot, uint format, int samples)
    {
        bindRbo(Renderbuffer, id); storage(Renderbuffer, samples, format, width, height); attach(Framebuffer, slot, Renderbuffer, id);
    }
    public void Invalidate() => dirty = true;
    public void Begin(int w, int h, float zoom, bool parallel)
    {
        if (width != w || height != h)
        {
            width = w; height = h; dirty = true;
            bitmap?.Dispose(); bitmap = new(new(w, h), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            bindFbo(Framebuffer, resolve); Allocate(output, Color, 0x8058, 0);
            if (check(Framebuffer) != 0x8CD5) throw new NotSupportedException("Resolve framebuffer");
            bindFbo(Framebuffer, draw); Allocate(color, Color, 0x8058, 4); Allocate(depth, DepthStencil, 0x88F0, 4);
            if (check(Framebuffer) != 0x8CD5) throw new NotSupportedException("Multisample framebuffer");
        }
        if (dirty)
        {
            foreach (var entry in cache.Values) { var id = entry.buffer; deleteBuffer(1, ref id); }
            cache.Clear(); cachedBytes = 0; dirty = false;
        }
        scale = zoom; ortho = parallel; focal = h * 1.45f;
        reference = 0; count = 0; mask = false;
        bindFbo(Framebuffer, draw); glViewport(0, 0, w, h);
        glClear(ColorBit | DepthBit | StencilBit);
        glMatrixMode(0x1701); glLoadIdentity();
        if (ortho) glOrtho(-w * .5 / zoom, w * .5 / zoom, -h * .5 / zoom, h * .5 / zoom, -100000, 100000);
        else
        {
            double n = DepthSurface.NearPlane(focal / zoom), x = w * .5 * n / focal, y = h * .5 * n / focal;
            glFrustum(-x, x, -y, y, n, 10000000);
        }
        glScalef(1, 1, -1);
    }
    public void Mask(int alpha)
    {
        Flush();
        if (++reference > 255) { glClear(StencilBit); reference = 1; }
        mask = true; glDisable(DepthTest); glEnable(Stencil); glEnable(Blend);
        // One stencil reference per ghost. Internal overlaps never accumulate opacity.
        glStencilFunc(0x0205, reference, 255); glDisableClientState(0x8076); glColor4ub(0, 0, 0, (byte)alpha);
    }
    public bool Replay(int frame)
    {
        if (!cache.TryGetValue(frame, out var entry)) return false;
        DrawBuffer(entry.buffer, entry.count); return true;
    }
    void DrawBuffer(uint id, int n)
    {
        bindBuffer(Buffer, id); glVertexPointer(3, 0x1406, 16, 0); glDrawArrays(4, 0, n); bindBuffer(Buffer, 0);
    }
    public void Solid(bool overlay)
    {
        Flush(); mask = false; glDisable(Stencil); glDisable(Blend); glEnable(DepthTest); glEnableClientState(0x8076);
        if (overlay) glClear(DepthBit);
    }
    public void Flush(int frame = -1)
    {
        if (count == 0) return;
        var pinned = GCHandle.Alloc(vertices, GCHandleType.Pinned);
        try
        {
            nint ptr = pinned.AddrOfPinnedObject();
            if (frame >= 0 && cachedBytes + count * 16L < 64 * 1024 * 1024)
            {
                genBuffer(1, out uint id); bindBuffer(Buffer, id);
                upload(Buffer, count * 16, ptr, 0x88E4);
                cache[frame] = (id, count); cachedBytes += count * 16L; DrawBuffer(id, count);
            }
            else
            {
                glVertexPointer(3, 0x1406, 16, ptr);
                if (!mask) glColorPointer(4, 0x1401, 16, ptr + 12);
                glDrawArrays(4, 0, count);
            }
        }
        finally { pinned.Free(); count = 0; }
    }
    public void Face(V a, V b, V c, uint x, uint y, uint z)
    {
        if (count + 3 > vertices.Length) Array.Resize(ref vertices, vertices.Length * 2);
        vertices[count++] = new(a, x); vertices[count++] = new(b, y); vertices[count++] = new(c, z);
    }
    public void Line(V a, V b, float radius, uint rgb)
    {
        float ra = radius * (ortho ? 1 / scale : a.Z / focal), rb = radius * (ortho ? 1 / scale : b.Z / focal);
        var dir = new V(b.X * ra - a.X * rb, b.Y * ra - a.Y * rb, 0);
        uint color = 0xff000000 | (rgb >> 16) | (rgb & 0xff00) | ((rgb & 255) << 16);
        if (dir.LengthSquared() < 1e-10f)
        {
            V prev = a + V.UnitX * ra;
            for (int i = 1; i <= 16; i++)
            {
                float angle = MathF.Tau * i / 16; var point = a + new V(MathF.Cos(angle), MathF.Sin(angle), 0) * ra;
                Face(a, prev, point, color, color, color); prev = point;
            }
        }
        else
        {
            var normal = V.Normalize(new V(-dir.Y, dir.X, 0));
            Face(a + normal * ra, a - normal * ra, b + normal * rb, color, color, color);
            Face(b + normal * rb, a - normal * ra, b - normal * rb, color, color, color);
        }
    }
    internal void Resolve()
    {
        Flush();
        bindFbo(0x8CA9, resolve); blit(0, 0, width, height, 0, 0, width, height, ColorBit, 0x2600);
        bindFbo(Framebuffer, resolve);
        using (var fb = bitmap!.Lock())
        {
            glPixelStorei(0x0D02, fb.RowBytes / 4);
            glReadPixels(0, 0, width, height, 0x80E1, 0x1401, fb.Address);
        }
        uint error = glGetError(); if (error != 0) throw new InvalidOperationException($"GL error {error:X}");
    }
    internal int Pixel(int x, int y)
    {
        using var fb = bitmap!.Lock();
        return Marshal.ReadInt32(fb.Address + y * fb.RowBytes + x * 4);
    }
    public void Redisplay(DrawingContext c, Rect bounds) => c.DrawImage(bitmap!, bounds);
    public void Present(DrawingContext c, Rect bounds)
    {
        Resolve();
        c.DrawImage(bitmap!, bounds);
    }
}
