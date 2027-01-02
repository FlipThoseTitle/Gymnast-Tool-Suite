using static System.Math;

namespace Gymnast_Tool_Suite.Views;

internal partial class Viewport
{
    // Render and pick the same projected quadrilateral, including perspective foreshortening.
    readonly record struct PlaneHandle(Point A, Point B, Point C, Point D, V Normal, V Signs)
    {
        static double Side(Point a, Point b, Point p) =>
            (b.X-a.X)*(p.Y-a.Y) - (b.Y-a.Y)*(p.X-a.X);
        internal bool Contains(Point p)
        {
            double sign = Sign(Side(A,B,C));
            return sign*Side(A,B,p)>=0 && sign*Side(B,C,p)>=0 &&
                   sign*Side(C,D,p)>=0 && sign*Side(D,A,p)>=0;
        }
        internal bool Visible(Point pivot) =>
            Abs(Side(A,B,C)) >= 35 && Abs(Side(C,D,A)) >= 35 &&
            !Contains(pivot) && Distance(pivot,A,B)>9 && Distance(pivot,B,C)>9 &&
            Distance(pivot,C,D)>9 && Distance(pivot,D,A)>9;
    }

    readonly List<PlaneHandle> planes = [];
    PlaneHandle plane, hoverPlane;

    void DrawPlanes(DrawingContext c, V origin, V[] basis)
    {
        float unit = 1/Scale(origin);
        for (int i=0;i<3;i++)
        {
            var normal = basis[i];
            var u = basis[(i+1)%3];
            var v = basis[(i+2)%3];
            Point Corner(float x,float y) => P(origin + (u*x + v*y)*unit);
            var handle = new PlaneHandle(Corner(16,16),Corner(31,16),Corner(31,31),Corner(16,31),normal,u+v);
            if (!handle.Visible(P(origin))) continue;
            planes.Add(handle);
            bool active = (drag || MovingPreview ? plane : hoverPlane).Normal == normal;
            var color = active ? gold : colors[i];
            var path = new StreamGeometry();
            using (var g = path.Open())
            {
                g.BeginFigure(handle.A,true);
                g.LineTo(handle.B);
                g.LineTo(handle.C);
                g.LineTo(handle.D);
                g.EndFigure(true);
            }
            using (c.PushOpacity(active ? .85 : .48)) c.DrawGeometry(color,null,path);
            c.DrawGeometry(null,new Pen(color,active ? 2 : 1.5),path);
        }
    }

    // Project a line through the pivot. In perspective the depth component
    // also changes the screen coordinates of an off-centre point.
    Vector AxisProjection(V origin,V direction)
    {
        Vector tangent = new(V.Dot(direction,Right),-V.Dot(direction,Up));
        if (ortho) return tangent;
        Vector offset = P(origin) - new Point(W/2,H/2);
        return tangent - offset*(V.Dot(direction,Forward)/(H*1.45));
    }

    V AxisDelta(V origin,V direction,Vector motion)
    {
        var line = AxisProjection(origin,direction);
        if (line.Length < .03) return direction * (float)(-motion.Y/Scale(origin));
        double distance = (motion.X*line.X+motion.Y*line.Y)/(line.X*line.X+line.Y*line.Y);
        // Invert the perspective divide, staying on this side of the vanishing point.
        double divisor = ortho ? 1 : Max(.05,1-distance*V.Dot(direction,Forward)/(H*1.45));
        return direction * (float)(distance/(divisor*Scale(origin)));
    }

    // Intersect the pointer rays with the original plane. Stop at the
    // horizon instead of flipping the selection behind the camera.
    V PlaneDelta(Point at)
    {
        var normal = plane.Normal;
        var eye = center-Forward*(float)(H*1.45/zoom);
        float facing = V.Dot(ortho ? Forward : V.Normalize(pivot-eye),normal);
        V HitPlane(Point point)
        {
            var onScreen = World(point,pivot);
            var ray = ortho ? Forward : V.Normalize(onScreen-eye);
            float divisor = V.Dot(ray,normal);
            if (divisor*Sign(facing) < .05f) return new V(float.NaN);
            var delta = onScreen-pivot;
            return delta-ray*(V.Dot(delta,normal)/divisor);
        }
        var motion = HitPlane(at)-HitPlane(down);
        if (!float.IsFinite(motion.LengthSquared())) return lastPlaneDelta;
        return lastPlaneDelta = motion-normal*V.Dot(motion,normal);
    }
    V lastPlaneDelta;

    V PlaneScale(Point at)
    {
        V delta = PlaneDelta(at)*plane.Signs*(Scale(pivot)/65);
        static float Factor(float value) => MathF.Exp(Clamp(value,-6,6));
        return new(Factor(delta.X),Factor(delta.Y),Factor(delta.Z));
    }
}
