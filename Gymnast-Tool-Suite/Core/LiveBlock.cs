using System.Numerics;

namespace Gymnast_Tool_Suite.Core;

// Shared by live and precomputed physics. Authored XML stays unchanged.
internal sealed class LiveBlock
{
    readonly V[] corners;
    readonly V offset, inverseInertia;
    V center, velocity, spin, grip, target;
    bool held;
    readonly bool collisible;
    internal Quaternion Rotation { get; private set; } = Quaternion.Identity;
    internal V Origin => center - V.Transform(offset,Rotation);

    internal LiveBlock(Element block, BlockTransform? start = null)
    {
        collisible = Floor.Enabled(block);
        V size = V.Max(new V(.01f),Blocks.Size(block));
        float rise = Blocks.Rise(block), h = Math.Max(.005f,size.Y-rise*.5f);
        // Centroid of a uniform prism whose roof height varies linearly in X.
        offset = new(size.X*rise/(12*h), (h*h+rise*rise/12)/(2*h)-size.Y*.5f,0);
        Rotation = start?.Rotation ?? block.Rotation;
        center = (start?.Position ?? block.Position)+V.Transform(offset,Rotation);
        corners = Enumerable.Range(0,8).Select(i => Blocks.Corner(i,size,rise)-offset).ToArray();
        // Unit mass, using the mean height for the wedge's inertia.
        float x = size.X*size.X, y = h*h, z = size.Z*size.Z;
        inverseInertia = new(12/(y+z),12/(x+z),12/(x+y));
    }

    internal void Align(V position, Quaternion rotation)
    {
        Rotation = rotation;
        center = position+V.Transform(offset,Rotation);
    }

    internal void Grab(V point)
    {
        if (!held) grip = V.Transform(point-center,Quaternion.Conjugate(Rotation));
        held = true;
        target = point;
    }
    internal void Release() => held = false;

    V Angular(V torque) => V.Transform(V.Transform(torque,Quaternion.Conjugate(Rotation))*inverseInertia,Rotation);
    V Speed(V r) => velocity+V.Cross(spin,r);
    float EffectiveMass(V r,V axis)
    {
        V cross = V.Cross(r,axis);
        return 1/(1+V.Dot(cross,Angular(cross)));
    }
    void Apply(V r,V impulse)
    {
        velocity += impulse;
        spin += Angular(V.Cross(r,impulse));
    }
    void Contact(V r,V normal)
    {
        float approach = V.Dot(Speed(r),normal);
        if (approach >= 0) return;
        float impulse = -approach*EffectiveMass(r,normal);
        Apply(r,normal*impulse);
        V motion = Speed(r);
        V slip = motion-normal*V.Dot(motion,normal);
        float speed = slip.Length();
        if (speed < .0001f) return;
        V tangent = slip/speed;
        Apply(r,-tangent*Math.Min(.65f*impulse,speed*EffectiveMass(r,tangent)));
    }

    internal void Correct(V origin,V push)
    {
        center = origin+V.Transform(offset,Rotation);
        if (push.LengthSquared()<1e-9f) return;
        var normal = V.Normalize(push);
        float min = float.MaxValue;
        foreach (var corner in corners) min = Math.Min(min,V.Dot(V.Transform(corner,Rotation),normal));
        foreach (var corner in corners)
        {
            var r = V.Transform(corner,Rotation);
            if (V.Dot(r,normal)<=min+.02f) Contact(r,normal);
        }
    }

    internal void KeepAboveGround()
    {
        foreach (var corner in corners) center.Y = Math.Max(center.Y,-V.Transform(corner,Rotation).Y);
    }

    internal void Step(float dt,SceneData scene)
    {
        int steps = Math.Clamp((int)MathF.Ceiling(dt*180),1,16);
        float h = dt/steps;
        for (int step=0;step<steps;step++)
        {
            velocity.Y -= scene.Gravity*h;
            velocity *= MathF.Exp(-(held ? 3f : .25f)*h);
            spin *= MathF.Exp(-(held ? 4f : .5f)*h);
            V arm = V.Transform(grip,Rotation);
            V goal = V.Clamp((target-center-arm)*35,new V(-1200),new V(1200));
            for (int pass=0;pass<8;pass++)
            {
                if (held)
                    for (int j=0;j<3;j++)
                    {
                        V axis = j==0 ? V.UnitX : j==1 ? V.UnitY : V.UnitZ;
                        Apply(arm,axis*((goal[j]-Speed(arm)[j])*EffectiveMass(arm,axis)));
                    }
                if (scene.Ground && collisible)
                    for (int i=0;i<8;i++)
                    {
                        var r = V.Transform(corners[pass%2==0 ? i : 7-i],Rotation);
                        if (center.Y+r.Y<=.015f) Contact(r,V.UnitY);
                    }
            }
            center += velocity*h;
            float rate = spin.Length();
            if (rate > .00001f)
            {
                V axis = spin/rate;
                rate = Math.Min(rate,35);
                spin = axis*rate;
                Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(axis,rate*h)*Rotation);
            }
            if (scene.Ground && collisible) KeepAboveGround();
        }
    }
}
