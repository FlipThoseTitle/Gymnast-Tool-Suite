using static System.Math;

namespace Gymnast_Tool_Suite.Views;

internal partial class Viewport
{
    // The color denotes the excluded axis. Keep the projected hit area in
    // logical pixels so zooming never makes a handle too small to grab.
    readonly record struct PlaneHandle(Point Center, Vector U, Vector W, V Normal, V Signs)
    {
        static double Cross(Vector a, Vector b) => a.X*b.Y-a.Y*b.X;
        internal bool Contains(Point p)
        {
            Vector d = p-Center;
            double area = Abs(Cross(U,W));
            return Abs(Cross(d,W)) <= area+2*W.Length && Abs(Cross(U,d)) <= area+2*U.Length;
        }
    }

    readonly List<PlaneHandle> planes = [];
    PlaneHandle plane, hoverPlane;

    void DrawPlanes(DrawingContext c, V origin, V[] basis)
    {
        var p = P(origin);
        var view = ortho ? Forward : V.Normalize(origin-center+Forward*(float)(H*1.45/zoom));
        Span<Point> tips = stackalloc Point[3];
        for (int i=0;i<3;i++) tips[i] = P(origin+basis[i]*(65/Scale(origin)));
        for (int i=0;i<3;i++)
        {
            var normal = basis[i];
            if (Abs(V.Dot(normal,view)) < .18f) continue;
            int first = (i+1)%3, second = (i+2)%3;
            Vector u = tips[first]-p, v = tips[second]-p;
            if (u.Length < 8 || v.Length < 8) continue;
            u /= u.Length; v /= v.Length;
            // Prefer the positive quadrant. Orbiting can put the third arrow
            // or another square there, so try the other quadrants as needed.
            PlaneHandle handle = default;
            double best = 0;
            for (int q=0;q<4;q++)
            {
                int su = q is 1 or 2 ? -1 : 1, sv = q is 1 or 3 ? -1 : 1;
                var diagonal = u*su+v*sv;
                if (diagonal.Length < .4) continue;
                var location = p+diagonal*(27/diagonal.Length);
                double clearance = 15;
                foreach (var tip in tips) clearance = Min(clearance,Distance(location,p,tip));
                foreach (var other in planes)
                    clearance = Min(clearance,((Vector)(other.Center-location)).Length-9);
                if (clearance <= best) continue;
                best = clearance;
                handle = new(location,u*7.5,v*7.5,normal,basis[first]*su+basis[second]*sv);
                if (best >= 15) break;
            }
            if (best < 10) continue;
            planes.Add(handle);
            bool active = (drag || MovingPreview ? plane : hoverPlane).Normal == normal;
            var color = active ? gold : colors[i];
            var a = handle.Center-handle.U-handle.W;
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(a,true);
                g.LineTo(a+handle.U*2);
                g.LineTo(a+handle.U*2+handle.W*2);
                g.LineTo(a+handle.W*2);
                g.EndFigure(true);
            }
            using (c.PushOpacity(active ? .85 : .48)) c.DrawGeometry(color,null,path);
            c.DrawGeometry(null,new Pen(color,active ? 2 : 1.5),path);
        }
    }

    // Intersect both pointer rays with the plane through the original pivot.
    // Subtracting the first hit keeps the object from snapping on mouse-down.
    V PlaneDelta(Point at)
    {
        var normal = plane.Normal;
        var eye = center-Forward*(float)(H*1.45/zoom);
        V HitPlane(Point point)
        {
            var onScreen = World(point,pivot);
            var ray = ortho ? Forward : V.Normalize(onScreen-eye);
            float divisor = V.Dot(ray,normal);
            if (Abs(divisor)<.05f) divisor=MathF.CopySign(.05f,divisor);
            var delta = onScreen-pivot;
            return delta-ray*(V.Dot(delta,normal)/divisor);
        }
        var motion = HitPlane(at)-HitPlane(down);
        return motion-normal*V.Dot(motion,normal);
    }

    V PlaneScale(Point at)
    {
        V delta = PlaneDelta(at)*plane.Signs*(Scale(pivot)/65);
        static float Factor(float value) => MathF.Exp(Clamp(value,-6,6));
        return new(Factor(delta.X),Factor(delta.Y),Factor(delta.Z));
    }
}
