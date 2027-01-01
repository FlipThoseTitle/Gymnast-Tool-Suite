using System.Runtime.CompilerServices;
using Matrix4 = System.Numerics.Matrix4x4;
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
    readonly FrameImages frames = new();
    WriteableBitmap? bitmap;
    public string Renderer { get; private set; } = "";
    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Vertex(V Point, uint Rgba);
    Vertex[] vertices = new Vertex[65536];
    // Screen bounds travel with cached geometry so a replay never rescans vertices.
    struct Coverage
    {
        public float Left, Top, Right, Bottom;
        public Coverage(int w, int h) { Left = w; Top = h; Right = Bottom = 0; }
        public void Include(float x, float y)
        {
            Left = MathF.Min(Left, x); Right = MathF.Max(Right, x);
            Top = MathF.Min(Top, y); Bottom = MathF.Max(Bottom, y);
        }
        public void Merge(Coverage other)
        {
            Left = MathF.Min(Left, other.Left); Right = MathF.Max(Right, other.Right);
            Top = MathF.Min(Top, other.Top); Bottom = MathF.Max(Bottom, other.Bottom);
        }
    }
    Coverage coverage;
    int x0, y0, cropWidth, cropHeight;
    readonly record struct MaskBuffer(uint BufferId, uint IndexId, int Count, V Min, V Max);
    Matrix4 camera = Matrix4.Identity, inverseCamera = Matrix4.Identity;
    bool worldSpace, screenGeometry, cachedLines;

    public void CameraChanged()
    {
        // A rig-only ghost contains fixed-pixel-width strokes. Rebuild those
        // on view changes, but preserve meshes even when they move offscreen.
        if (cachedLines) Invalidate();
    }
    public void SetCamera(V center, V right, V up, V forward, float distance)
    {
        camera = new Matrix4(
            right.X, -up.X, forward.X, 0,
            right.Y, -up.Y, forward.Y, 0,
            right.Z, -up.Z, forward.Z, 0,
            -V.Dot(center, right), V.Dot(center, up), distance - V.Dot(center, forward), 1);
        Matrix4.Invert(camera, out inverseCamera);
    }
    void UseWorldSpace(bool enabled)
    {
        if (worldSpace == enabled) return;
        worldSpace = enabled;
        glMatrixMode(0x1700);
        if (enabled) glLoadMatrixf(in camera); else glLoadIdentity();
    }
    readonly Dictionary<int, MaskBuffer> cache = [];
    readonly Dictionary<V, ushort> unique = [];
    V[] positions = [];
    ushort[] indices = [];
    const uint ElementBuffer = 0x8893;
    const int MaskBudget = 64 * 1024 * 1024;
    long cachedBytes;
    delegate void Generate(int n, out uint id);
    delegate void Bind(uint target, uint id);
    delegate void Storage(uint target, int samples, uint format, int width, int height);
    delegate void Attach(uint target, uint slot, uint kind, uint id);
    delegate uint Check(uint target);
    delegate void Blit(int x, int y, int w, int h, int x2, int y2, int w2, int h2, uint bits, uint filter);
    const uint PixelPack = 0x88EB;
    uint transfer;
    int capacity;
    delegate void Download(uint target, nint offset, nint bytes, nint dest);
    Download download = null!;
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
            download = Load<Download>("glGetBufferSubData");
            genBuffer(1, out transfer);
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
        frames.Dispose(); bitmap = null;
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
            width = w; height = h;
            frames.Dispose(); bitmap = null;
            bindFbo(Framebuffer, resolve); Allocate(output, Color, 0x8058, 0);
            if (check(Framebuffer) != 0x8CD5) throw new NotSupportedException("Resolve framebuffer");
            bindFbo(Framebuffer, draw); Allocate(color, Color, 0x8058, 4); Allocate(depth, DepthStencil, 0x88F0, 4);
            if (check(Framebuffer) != 0x8CD5) throw new NotSupportedException("Multisample framebuffer");
        }
        if (dirty)
        {
            foreach (var entry in cache.Values)
            {
                var id = entry.BufferId; deleteBuffer(1, ref id);
                id = entry.IndexId; deleteBuffer(1, ref id);
            }
            cache.Clear(); cachedBytes = 0; cachedLines = false; dirty = false;
        }
        UseWorldSpace(false); screenGeometry = false;
        coverage = new(w, h);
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
        screenGeometry = false;
        if (++reference > 255) { glClear(StencilBit); reference = 1; }
        if (!mask)
        {
            mask = true; glDisable(DepthTest); glEnable(Stencil); glEnable(Blend);
            glDisableClientState(0x8076);
        }
        // One stencil reference per ghost. Internal overlaps never accumulate opacity.
        glStencilFunc(0x0205, reference, 255);
        glColor4ub(0, 0, 0, (byte)alpha);
    }
    public bool Replay(int frame)
    {
        if (!cache.TryGetValue(frame, out var entry)) return false;
        DrawBuffer(entry); return true;
    }
    void DrawBuffer(MaskBuffer entry)
    {
        // Project eight corners instead of walking every triangle on each orbit.
        var bounds = new Coverage(width, height);
        float near = DepthSurface.NearPlane(focal / scale);
        for (int i = 0; i < 8; i++)
        {
            var corner = new V((i & 1) == 0 ? entry.Min.X : entry.Max.X,
                (i & 2) == 0 ? entry.Min.Y : entry.Max.Y, (i & 4) == 0 ? entry.Min.Z : entry.Max.Z);
            var p = V.Transform(corner, camera);
            if (!ortho && p.Z < near) { bounds.Include(0, 0); bounds.Include(width, height); break; }
            float factor = ortho ? scale : focal / p.Z;
            bounds.Include(width * .5f + p.X * factor, height * .5f + p.Y * factor);
        }
        if (bounds.Right <= 0 || bounds.Bottom <= 0 || bounds.Left >= width || bounds.Top >= height) return;
        coverage.Merge(bounds);
        UseWorldSpace(true);
        bindBuffer(Buffer, entry.BufferId);
        bindBuffer(ElementBuffer, entry.IndexId);
        glVertexPointer(3, 0x1406, 12, 0);
        glDrawElements(4, entry.Count, 0x1403, 0);
        bindBuffer(ElementBuffer, 0); bindBuffer(Buffer, 0);
    }
    uint UploadArray(uint target, Array data, int bytes)
    {
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            genBuffer(1, out uint id); bindBuffer(target, id);
            upload(target, bytes, pinned.AddrOfPinnedObject(), 0x88E4);
            return id;
        }
        finally { pinned.Free(); }
    }
    // Ghost triangles use one uniform color. Share their repeated corners and
    // omit color attributes so substantially longer clips fit the same budget.
    bool CacheMask(int frame)
    {
        if (cachedBytes + count * 2L > MaskBudget) return false;
        if (indices.Length < count) Array.Resize(ref indices, vertices.Length);
        if (positions.Length < count && positions.Length < 65536)
            Array.Resize(ref positions, Math.Min(65536, vertices.Length));
        unique.Clear();
        V min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        for (int i = 0; i < count; i++)
        {
            V p = vertices[i].Point;
            if (!unique.TryGetValue(p, out ushort index))
            {
                if (unique.Count > ushort.MaxValue) return false;
                index = (ushort)unique.Count;
                unique.Add(p, index);
                V world = V.Transform(p, inverseCamera);
                positions[index] = world;
                min = V.Min(min, world); max = V.Max(max, world);
            }
            indices[i] = index;
        }
        int bytes = unique.Count * 12 + count * 2;
        if (cachedBytes + bytes > MaskBudget) return false;
        var entry = new MaskBuffer(UploadArray(Buffer, positions, unique.Count * 12),
            UploadArray(ElementBuffer, indices, count * 2), count, min, max);
        cachedLines |= screenGeometry;
        cache[frame] = entry; cachedBytes += bytes;
        DrawBuffer(entry); return true;
    }
    public void Solid(bool overlay)
    {
        // Start rasterizing the shadow or solid batch while the CPU builds
        // the next pass. Otherwise the driver may wait until readback to submit.
        bool submitted = count != 0;
        Flush();
        if (submitted) glFlush();
        UseWorldSpace(false); mask = false; glDisable(Stencil); glDisable(Blend); glEnable(DepthTest); glEnableClientState(0x8076);
        if (overlay) glClear(DepthBit);
    }
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Flush(int frame = -1)
    {
        if (count == 0) return;
        if (frame >= 0 && CacheMask(frame)) { count = 0; return; }
        UseWorldSpace(false);
        var bounds = new Coverage(width, height);
        float near = DepthSurface.NearPlane(focal / scale);
        for (int i = 0; i < count; i++)
        {
            var p = vertices[i].Point;
            // Clipped triangles can cross any edge of the viewport.
            if (!ortho && p.Z < near) { bounds.Include(0, 0); bounds.Include(width, height); break; }
            float factor = ortho ? scale : focal / p.Z;
            bounds.Include(width * .5f + p.X * factor, height * .5f + p.Y * factor);
        }
        if (bounds.Right <= 0 || bounds.Bottom <= 0 || bounds.Left >= width || bounds.Top >= height)
        {
            count = 0; return;
        }
        coverage.Merge(bounds);
        var pinned = GCHandle.Alloc(vertices, GCHandleType.Pinned);
        try
        {
            nint ptr = pinned.AddrOfPinnedObject();
            glVertexPointer(3, 0x1406, 16, ptr);
            if (!mask) glColorPointer(4, 0x1401, 16, ptr + 12);
            glDrawArrays(4, 0, count);
        }
        finally { pinned.Free(); count = 0; }
    }
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Face(V a, V b, V c, uint x, uint y, uint z)
    {
        if (count + 3 > vertices.Length) Array.Resize(ref vertices, vertices.Length * 2);
        vertices[count++] = new(a, x); vertices[count++] = new(b, y); vertices[count++] = new(c, z);
    }
    public void Line(V a, V b, float radius, uint rgb)
    {
        screenGeometry = true;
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
        BeginResolve();
        Readback();
    }
    internal void BeginResolve()
    {
        Flush();
        // Read back only tiles containing actual geometry.
        const int tile = 64;
        x0 = Math.Clamp((int)MathF.Floor((coverage.Left - 2) / tile) * tile, 0, width);
        y0 = Math.Clamp((int)MathF.Floor((coverage.Top - 2) / tile) * tile, 0, height);
        int x1 = Math.Clamp((int)MathF.Ceiling((coverage.Right + 2) / tile) * tile, 0, width);
        int y1 = Math.Clamp((int)MathF.Ceiling((coverage.Bottom + 2) / tile) * tile, 0, height);
        cropWidth = x1 - x0; cropHeight = y1 - y0;
        if (cropWidth <= 0 || cropHeight <= 0) return;
        bindFbo(0x8CA9, resolve);
        blit(x0, y0, x1, y1, x0, y0, x1, y1, ColorBit, 0x2600);
        bindFbo(Framebuffer, resolve);
        // Queue the copy before the floor and marker work, still presenting this frame.
        bitmap = frames.Acquire(cropWidth, cropHeight);
        bindBuffer(PixelPack, transfer);
        int bytes = checked(bitmap.PixelSize.Width * cropHeight * 4);
        if (capacity < bytes)
        {
            upload(PixelPack, bytes, 0, 0x88E1); // GL_STREAM_READ
            capacity = bytes;
        }
        glPixelStorei(0x0D02, bitmap.PixelSize.Width);
        glReadPixels(x0, y0, cropWidth, cropHeight, 0x80E1, 0x1401, 0);
        bindBuffer(PixelPack, 0);
        glFlush();
    }
    void Readback()
    {
        if (cropWidth <= 0 || cropHeight <= 0) return;
        bindBuffer(PixelPack, transfer);
        using (var fb = bitmap!.Lock())
        {
            int stride = bitmap.PixelSize.Width * 4;
            if (fb.RowBytes == stride) download(PixelPack, 0, stride * cropHeight, fb.Address);
            else for (int row = 0; row < cropHeight; row++)
                download(PixelPack, row * stride, cropWidth * 4, fb.Address + row * fb.RowBytes);
        }
        bindBuffer(PixelPack, 0);
        uint error = glGetError(); if (error != 0) throw new InvalidOperationException($"GL error {error:X}");
    }
    internal int Pixel(int x, int y)
    {
        x -= x0; y -= y0;
        if (x < 0 || y < 0 || x >= cropWidth || y >= cropHeight) return 0;
        using var fb = bitmap!.Lock();
        return Marshal.ReadInt32(fb.Address + y * fb.RowBytes + x * 4);
    }
    public void Redisplay(DrawingContext c, Rect bounds)
    {
        if (cropWidth <= 0 || cropHeight <= 0) return;
        double dx = bounds.Width / width, dy = bounds.Height / height;
        frames.Draw(c, new Rect(0, 0, cropWidth, cropHeight),
            new Rect(bounds.X + x0 * dx, bounds.Y + y0 * dy, cropWidth * dx, cropHeight * dy));
    }
    public void Present(DrawingContext c, Rect bounds)
    {
        Readback();
        Redisplay(c, bounds);
    }
}
