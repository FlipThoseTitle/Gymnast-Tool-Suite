using System.Runtime.CompilerServices;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using static System.MathF;
using IntBatch = System.Numerics.Vector<int>;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Checks")]
namespace Gymnast_Tool_Suite.Views;

// All viewports own their depth, coverage and object ID buffers. Nearer surfaces
// have larger reciprocal Z (or negative view Z for parallel projection).
internal sealed class DepthSurface : IDisposable
{
    internal GpuSurface? Gpu;
    int width, height;
    int[] pixels = [], owners = [], stamp = [];
    float[] depth = [];
    int layer, alpha, id, firstId;
    int[] rowStart = [], rowEnd = [];
    bool remember;
    internal readonly record struct Run(int Start, int End);
    bool mask, parallel, black, outline, lightOrtho;
    float offsetX, offsetY;
    float focal, scale, distance;
    V? shadowSlope;
    V origin, right, up, forward;
    readonly FrameImages frames = new();
    WriteableBitmap? bitmap;
    readonly List<(Model?, Element?)> objects = [];
    public void Dispose() { frames.Dispose(); bitmap = null; }
    public void Begin(int w, int h, V center, V horizontal, V vertical, V direction, float zoom, bool ortho, bool silhouette, bool aligned = false)
    {
        if (Gpu == null)
        {
            // Keep the buffers when switching between interactive and resting resolution.
            width = w; height = h;
            int size = w * h;
            if (pixels.Length < size)
            {
                pixels = new int[size]; owners = new int[size]; stamp = new int[size]; depth = new float[size];
            }
            else
            {
                Array.Clear(pixels, 0, size);
                Array.Clear(owners, 0, size);
            }
            if (rowStart.Length < h) { rowStart = new int[h]; rowEnd = new int[h]; }
            firstId = 1;
        }
        objects.Clear(); objects.Add(default);
        lightOrtho = ortho && aligned;
        mask = false; black = silhouette; parallel = ortho; scale = zoom;
        offsetX = w * .5f; offsetY = h * .5f;
        focal = h * 1.45f; distance = focal / scale;
        origin = center; right = horizontal; up = vertical; forward = direction;
        Gpu?.SetCamera(center, right, up, forward, parallel ? 0 : distance);
    }
    public void PickRegion(int w, int h, int x, int y)
    {
        offsetX += w * .5f - x - .5f; offsetY += h * .5f - y - .5f;
        focal = h * 1.45f; distance = focal / scale;
    }
    internal bool PreviewMaterial { get; set; }
    int maskTint;
    public void BeginBlueOverlay(int opacity)
    {
        BeginMask(opacity);
        // Premultiplied blue for a single coverage pass over the whole mesh.
        maskTint = (opacity * 115 / 255 << 8) | opacity;
    }
    public void BeginMask(int opacity, V? slope = null, bool capture = false)
    {
        maskTint = 0;
        Gpu?.Mask(opacity);
        remember = capture && Gpu == null;
        if (remember) { Array.Fill(rowStart, width); Array.Fill(rowEnd, -1); }
        // Mask IDs persist across frames. Only clear coverage on counter wrap.
        if (layer == int.MaxValue) { Array.Clear(stamp); layer = 0; }
        mask = true; layer++; alpha = opacity; shadowSlope = slope;
    }
    public void Solid(bool overlay = false)
    {
        Gpu?.Solid(overlay);
        mask = false;
        if (overlay) firstId = objects.Count;
    }
    public void Object(Model m, Element e, bool selected)
    {
        outline = selected && !PreviewMaterial;
        if (mask || Gpu != null) return;
        id = objects.Count; objects.Add((m, e));
    }
    public int Pixel(int x, int y) => pixels[y * width + x];
    public (Model?, Element?) Pick(int x, int y, int tolerance, Model? restrict, bool edges)
    {
        int best = 0, score = int.MaxValue;
        for (int j = Math.Max(0, y - tolerance); j <= Math.Min(height - 1, y + tolerance); j++)
            for (int i = Math.Max(0, x - tolerance); i <= Math.Min(width - 1, x + tolerance); i++)
            {
                int key = owners[j * width + i]; if (key == 0) continue;
                var (m, e) = objects[key];
                if (restrict != null && (restrict != m || !e!.Point && !(edges && e.Type == "Edge"))) continue;
                int d = (i - x) * (i - x) + (j - y) * (j - y);
                if (d > tolerance * tolerance) continue;
                if (!e!.Point)
                {
                    if (e.Section == "Figures" && d != 0) continue;
                    d += e.Section == "Figures" ? 20000 : 10000;
                }
                if (d < score) { score = d; best = key; }
            }
        return objects[best];
    }
    int left, top, cropWidth, cropHeight;
    public void Redisplay(DrawingContext context, Rect bounds)
    {
        if (cropWidth == 0 || bitmap == null) return;
        double dx = bounds.Width / width, dy = bounds.Height / height;
        using var interpolation = context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.LowQuality });
        frames.Draw(context, new Rect(0, 0, cropWidth, cropHeight),
            new Rect(bounds.X + left * dx, bounds.Y + top * dy, cropWidth * dx, cropHeight * dy));
    }
    public void Present(DrawingContext context, Rect bounds)
    {
        if (Gpu != null) { Gpu.Present(context, bounds); return; }
        // Scan the finished rows so masks, shadows and replayed ghosts are included.
        left = width; top = height;
        int right = 0, bottom = 0;
        for (int y = 0; y < height; y++)
        {
            var row = pixels.AsSpan(y * width, width);
            int first = row.IndexOfAnyExcept(0);
            if (first < 0) continue;
            left = Math.Min(left, first);
            right = Math.Max(right, row.LastIndexOfAnyExcept(0) + 1);
            top = Math.Min(top, y);
            bottom = y + 1;
        }
        if (right == 0) { cropWidth = 0; return; }
        // Align to even boundaries for the 2x supersampled image.
        left &= ~1; top &= ~1;
        cropWidth = Math.Min(width, (right + 1) & ~1) - left;
        cropHeight = Math.Min(height, (bottom + 1) & ~1) - top;
        bitmap = frames.Acquire(cropWidth, cropHeight);
        using (var fb = bitmap.Lock())
            for (int y = 0; y < cropHeight; y++)
                Marshal.Copy(pixels, (top + y) * width + left, fb.Address + y * fb.RowBytes, cropWidth);
        Redisplay(context, bounds);
    }
    // Store only covered horizontal runs. A frame can be reused with a different
    // opacity when the playhead moves, without keeping a screen-sized bitmap.
    internal Run[] Capture()
    {
        List<Run> result = [];
        for (int y = 0; y < height; y++)
        {
            int i = y * width + rowStart[y], end = y * width + rowEnd[y];
            while (i <= end)
            {
                if (stamp[i] != layer) { i++; continue; }
                int start = i;
                while (i <= end && stamp[i] == layer) i++;
                result.Add(new(start, i));
            }
        }
        return result.ToArray();
    }
    internal void Replay(Run[] spans, int opacity)
    {
        var factor = new IntBatch(255 - opacity);
        var alphaBits = new IntBatch(opacity << 24);
        foreach (var span in spans)
        {
            int i = span.Start;
            // Rounded division by 255 is exact for the 8-bit products here.
            if (System.Numerics.Vector.IsHardwareAccelerated)
                for (; i <= span.End - IntBatch.Count; i += IntBatch.Count)
                {
                    var old = new IntBatch(pixels, i) >>> 24;
                    var value = old * factor + new IntBatch(128);
                    var scaled = (value + (value >> 8)) >> 8;
                    (alphaBits + (scaled << 24)).CopyTo(pixels, i);
                }
            for (; i < span.End; i++)
            {
                int old = pixels[i] >>> 24;
                pixels[i] = (opacity + (old * (255 - opacity) + 127) / 255) << 24;
            }
        }
    }
    void Write(int index, float z, int color)
    {
        if (mask)
        {
            // The complete pose contributes at most once to any one pixel.
            if (stamp[index] == layer) return;
            stamp[index] = layer;
            if (remember)
            {
                int y = index / width, x = index - y * width;
                if (x < rowStart[y]) rowStart[y] = x;
                if (x > rowEnd[y]) rowEnd[y] = x;
            }
            int old = (int)((uint)pixels[index] >> 24);
            pixels[index] = ((alpha + (old * (255 - alpha) + 127) / 255) << 24) | maskTint;
        }
        else if (owners[index] < firstId || z > depth[index])
        {
            depth[index] = z; owners[index] = id;
            pixels[index] = outline ? unchecked((int)0xffffd000) : color;
        }
    }
    V View(V p)
    {
        if (mask && shadowSlope is V slope) p = new(p.X + p.Y * slope.X, 0, p.Z + p.Y * slope.Z);
        var d = p - origin;
        return new(V.Dot(d, right), -V.Dot(d, up), V.Dot(d, forward) + (parallel ? 0 : distance));
    }
    V Project(V p)
    {
        var s = parallel ? scale : focal / p.Z;
        return new(offsetX + p.X * s, offsetY + p.Y * s, parallel ? -p.Z : 1 / p.Z);
    }
    // Keep useful depth precision around the orbit target as the user zooms.
    internal static float NearPlane(float focusDistance) => Max(.001f, focusDistance * .02f);
    float Near => NearPlane(distance);
    // Two broad vertical lights keep the middle of a rounded limb dark.
    // Side fill separates adjacent upright faces as the camera orbits.
    float Light(V normal, V point)
    {
        if (PreviewMaterial)
        {
            // A soft upper-left key and frontal fill keep the green form
            // readable in both orthographic and perspective views.
            float facing = Math.Max(0, -V.Dot(normal,forward));
            float diffuse = Math.Max(0, V.Dot(normal, .7f*up - .32f*right - .63f*forward));
            return Math.Min(255f, 85 + 54*facing + 128*diffuse);
        }
        float vertical = Abs(normal.Y);
        float rolloff = vertical * (.28f + .72f * vertical);
        float band = (normal.Y > 0 ? 64f : 58f) * rolloff;
        float fill = 8f * V.Dot(normal, -forward) - 9f * V.Dot(normal, right);
        // A shallow falloff across depth gives broad planar surfaces a soft gradient.
        float offset = V.Dot(point - origin, forward) / distance;
        float falloff = Math.Clamp(offset * (30f + 45f * vertical), -12f, 12f);
        // Lift the midtones and retain the brighter rims in straight-on views.
        if (lightOrtho) return Math.Clamp(109f + 1.15f * band + fill - falloff, 96f, 199f);
        return Math.Clamp(75f + band + fill - falloff, 62f, 155f);
    }
    // The software framebuffer stores BGRA, OpenGL vertex colors store RGBA.
    static uint Lime(int light, bool gpu)
    {
        uint r = (uint)(light * 136 / 255), g = (uint)(light * 207 / 255), b = (uint)(light * 46 / 255);
        return 0xff000000 | (g << 8) | (gpu ? (b << 16) | r : (r << 16) | b);
    }
    public void Triangle(V a, V b, V c)
    {
        var normal = V.Cross(b - a, c - a);
        if (normal.LengthSquared() < 1e-12f) return;
        normal = V.Normalize(normal);
        // Both windings are accepted. Use the actual camera side of the plane
        // for perspective so a large coplanar quad never shows a diagonal seam.
        var toSurface = parallel ? forward : a - origin + forward * distance;
        if (V.Dot(normal, toSurface) > 0) normal = -normal;
        if (mask || black && !PreviewMaterial) Face(View(a), View(b), View(c), 0, 0, 0);
        else Face(View(a), View(b), View(c), Light(normal, a), Light(normal, b), Light(normal, c));
    }
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Face(V a, V b, V c, float l0, float l1, float l2)
    {
        if (Gpu != null)
        {
            uint ColorOf(float light) => PreviewMaterial ? Lime((int)light,true) : outline ? 0xff00d0ff : black || mask ? 0xff000000 : 0xff000000 | ((uint)light * 0x010101);
            Gpu.Face(a, b, c, ColorOf(l0), ColorOf(l1), ColorOf(l2)); return;
        }
        if (parallel || Min(a.Z, Min(b.Z, c.Z)) >= Near)
        {
            Fill(Project(a), Project(b), Project(c), l0, l1, l2); return;
        }
        if (Max(a.Z, Max(b.Z, c.Z)) < Near) return;
        Span<V> input = stackalloc V[] { a, b, c };
        Span<float> shade = stackalloc float[] { l0, l1, l2 };
        Span<V> points = stackalloc V[4]; Span<float> light = stackalloc float[4];
        int count = 0;
        for (int i = 0; i < 3; i++)
        {
            int j = (i + 1) % 3; var p = input[i]; var q = input[j];
            if (p.Z >= Near) { points[count] = Project(p); light[count++] = shade[i]; }
            if ((p.Z >= Near) == (q.Z >= Near)) continue;
            float t = (Near - p.Z) / (q.Z - p.Z);
            var cut = V.Lerp(p, q, t); cut.Z = Near;
            points[count] = Project(cut); light[count++] = shade[i] + (shade[j] - shade[i]) * t;
        }
        for (int i = 2; i < count; i++) Fill(points[0], points[i - 1], points[i], light[0], light[i - 1], light[i]);
    }
    void Fill(V a, V b, V c, float l0, float l1, float l2)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, ex = c.X - a.X, ey = c.Y - a.Y;
        float det = dx * ey - dy * ex;
        if (Abs(det) < 1e-7f || !float.IsFinite(det)) return;
        int x0 = (int)Max(0, Floor(Min(a.X, Min(b.X, c.X)))), x1 = (int)Min(width - 1, Max(a.X, Max(b.X, c.X)));
        int y0 = (int)Max(0, Floor(Min(a.Y, Min(b.Y, c.Y)))), y1 = (int)Min(height - 1, Max(a.Y, Max(b.Y, c.Y)));
        if (x0 > x1 || y0 > y1) return;
        float du = ey / det, dv = -dy / det;
        for (int y = y0; y <= y1; y++)
        {
            float u = ((x0 + .5f - a.X) * ey - (y + .5f - a.Y) * ex) / det;
            float v = ((y + .5f - a.Y) * dx - (x0 + .5f - a.X) * dy) / det;
            for (int x = x0; x <= x1; x++, u += du, v += dv)
            {
                if (u < -.00001f || v < -.00001f || u + v > 1.00001f) continue;
                float z = a.Z + (b.Z - a.Z) * u + (c.Z - a.Z) * v;
                int value = mask || black && !PreviewMaterial ? 0 : (int)(l0 + (l1 - l0) * u + (l2 - l0) * v);
                Write(y * width + x, z, PreviewMaterial ? unchecked((int)Lime(value,false)) : unchecked((int)0xff000000) | value * 0x010101);
            }
        }
    }
    public void Segment(V start, V end, float radius, int rgb)
    {
        V a = View(start), b = View(end);
        if (!parallel)
        {
            if (Max(a.Z, b.Z) < Near) return;
            if (a.Z < Near) a = V.Lerp(a, b, (Near - a.Z) / (b.Z - a.Z));
            if (b.Z < Near) b = V.Lerp(b, a, (Near - b.Z) / (a.Z - b.Z));
        }
        if (Gpu != null) { Gpu.Line(a, b, radius, (uint)(outline ? 0xffd000 : rgb)); return; }
        var p = Project(a); var q = Project(b);
        float dx = q.X - p.X, dy = q.Y - p.Y, len = Max(.000001f, dx * dx + dy * dy);
        int y0 = (int)Max(0, Floor(Min(p.Y, q.Y) - radius)), y1 = (int)Min(height - 1, Max(p.Y, q.Y) + radius);
        for (int y = y0; y <= y1; y++)
        {
            float row = y + .5f - p.Y;
            float left = Min(p.X, q.X) - radius, right = Max(p.X, q.X) + radius;
            if (Abs(dy) > .001f)
            {
                float mid = p.X + row * dx / dy, span = radius * Sqrt(len) / Abs(dy);
                left = Max(left, mid - span); right = Min(right, mid + span);
            }
            for (int x = (int)Max(0, Floor(left)); x <= (int)Min(width - 1, right); x++)
            {
                float col = x + .5f - p.X, t = Math.Clamp((col * dx + row * dy) / len, 0, 1);
                float sx = col - t * dx, sy = row - t * dy;
                if (sx * sx + sy * sy <= radius * radius) Write(y * width + x, p.Z + t * (q.Z - p.Z), unchecked((int)0xff000000) | rgb);
            }
        }
    }
    const int CapSteps = 2, RingSize = 8;
    static readonly (float sin, float cos)[] ringAngles = Enumerable.Range(0, RingSize)
        .Select(i => SinCos(Tau * i / RingSize)).ToArray();
    static readonly (float sin, float cos)[] capAngles = Enumerable.Range(-CapSteps, CapSteps * 2 + 1)
        .Select(i => SinCos(i * PI / (2 * CapSteps))).ToArray();

    internal readonly record struct Sample(V Point, V Normal);
    internal const int CapsuleSize = (2 * CapSteps + 2) * RingSize;

    public void Capsule(V a, V b, float r, float s)
    {
        Span<Sample> mesh = stackalloc Sample[CapsuleSize];
        BuildCapsule(a, b, r, s, mesh);
        Capsule(mesh);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void BuildCapsule(V a, V b, float r, float s, Span<Sample> mesh)
    {
        // Tapered surface with two hemispheres, also valid for a zero-length sphere.
        var axis = V.DistanceSquared(a, b) < 1e-10f ? V.UnitY : V.Normalize(b - a);
        var u = V.Normalize(V.Cross(axis, Abs(axis.Y) < .95f ? V.UnitY : V.UnitX));
        var v = V.Cross(axis, u);
        float length = V.Distance(a, b);
        float taper = length > .0001f ? Math.Clamp((r - s) / length, -1f, 1f) : 0;
        const int steps = CapSteps, n = RingSize;
        Span<V> ring = stackalloc V[n];
        for (int i = 0; i < n; i++) ring[i] = u * ringAngles[i].cos + v * ringAngles[i].sin;
        for (int j = 0; j <= 2 * steps + 1; j++)
        {
            bool bottom = j <= steps;
            var (h, w) = capAngles[bottom ? j : j - 1];
            for (int i = 0; i < n; i++)
            {
                V normal = ring[i] * w + axis * h;
                var point = (bottom ? a : b) + normal * (bottom ? r : s);
                // Blend the slope of the barrel into both caps without moving vertices.
                if (taper != 0 && w > .001f)
                    normal = V.Normalize(normal + axis * (taper * w * w * w));
                mesh[j * n + i] = new(point, normal);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal void Capsule(ReadOnlySpan<Sample> mesh)
    {
        const int steps = CapSteps, n = RingSize;
        Span<V> previous = stackalloc V[n], current = stackalloc V[n];
        Span<float> before = stackalloc float[n], after = stackalloc float[n];
        for (int j = 0; j <= 2 * steps + 1; j++)
        {
            for (int i = 0; i < n; i++)
            {
                var sample = mesh[j * n + i];
                current[i] = View(sample.Point);
                after[i] = mask || black && !PreviewMaterial ? 0 : Light(sample.Normal, sample.Point);
            }
            if (j > 0) for (int i = 0; i < n; i++)
            {
                int k = (i + 1) % n;
                if (j > 1) Face(previous[i], previous[k], current[i], before[i], before[k], after[i]);
                if (j <= 2 * steps) Face(previous[k], current[k], current[i], before[k], after[k], after[i]);
            }
            current.CopyTo(previous); after.CopyTo(before);
        }
    }
}
