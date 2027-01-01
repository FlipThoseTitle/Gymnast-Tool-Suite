using System.Numerics;

namespace Gymnast_Tool_Suite.Core;

// Editor adapter for an XML cage. Only the eight points carry motion.
// Recover the gizmo transform from opposite faces after each XML solve.
internal sealed class LiveBlock
{
    readonly V[] local = new V[8], current = new V[8], previous = new V[8];
    readonly Simulation.Link[] links;
    readonly V size, offset;
    readonly float rise;
    readonly float[] weights = new float[8];
    readonly bool collisible;
    bool held;
    V target;
    internal Quaternion Rotation { get; private set; }
    internal V Origin { get; private set; }

    internal LiveBlock(Element block, BlockTransform? start = null)
    {
        var mesh = Blocks.Geometry(block,[]);
        var nodes = mesh.Nodes.ToArray();
        collisible = Floor.Enabled(nodes[0]);
        size = Blocks.Size(block);
        rise = Blocks.Rise(block);
        for (int i=0;i<8;i++) local[i] = Blocks.Corner(i,size,rise);
        offset = new(0,-rise*.25f,0);
        var ids = nodes.Select((n,i)=>(n.Name,i)).ToDictionary(t=>t.Name,t=>t.i);
        links = mesh.Items.Where(e=>e.Type=="Edge").Select(e=>
        {
            int a=ids[e["End1"]], b=ids[e["End2"]];
            var delta=local[b]-local[a];
            return new Simulation.Link(a,b,e.F("Length"),.5f,delta.LengthSquared()>1e-12f ? V.Normalize(delta) : V.UnitX);
        }).ToArray();
        Align(start?.Position ?? block.Position,start?.Rotation ?? block.Rotation);
    }

    internal void Align(V position, Quaternion rotation, bool clearMotion = false)
    {
        Origin=position;
        Rotation=rotation;
        for (int i=0;i<8;i++)
        {
            V motion=clearMotion ? V.Zero : current[i]-previous[i];
            current[i]=position+V.Transform(local[i],rotation);
            previous[i]=current[i]-motion;
        }
    }

    internal void Grab(V point)
    {
        if (!held)
        {
            V p=V.Transform(point-Origin,Quaternion.Conjugate(Rotation))+size*.5f;
            float x=Math.Clamp(p.X/size.X,0,1), z=Math.Clamp(p.Z/size.Z,0,1);
            float y=Math.Clamp(p.Y/Math.Max(.001f,size.Y-rise*(1-x)),0,1);
            float sum=0;
            for (int i=0;i<8;i++)
            {
                weights[i]=((i&1)==0?1-x:x)*((i&2)==0?1-y:y)*((i&4)==0?1-z:z);
                sum+=weights[i]*weights[i];
            }
            inverseWeight=1/sum;
        }
        held=true;
        target=point;
    }
    float inverseWeight;
    internal void Release() => held=false;

    void Fit()
    {
        V mean=default, up=default, forward=default;
        for (int i=0;i<8;i++)
        {
            mean+=current[i];
            if ((i&2)!=0) up+=current[i]-current[i^2];
            if ((i&4)!=0) forward+=current[i]-current[i^4];
        }
        var right=V.Cross(up,forward);
        if (right.LengthSquared()>1e-12f && up.LengthSquared()>1e-12f)
        {
            right=V.Normalize(right);
            up=V.Normalize(up);
            forward=V.Cross(right,up);
            Rotation=Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(new(
                right.X,right.Y,right.Z,0, up.X,up.Y,up.Z,0,
                forward.X,forward.Y,forward.Z,0, 0,0,0,1)));
        }
        Origin=mean/8-V.Transform(offset,Rotation);
    }

    internal void Correct(V origin,V push)
    {
        if (push.LengthSquared()<1e-12f) return;
        // A platform corrects the contact, not the whole body's velocity.
        var normal=V.Normalize(push);
        float min=float.MaxValue;
        for (int i=0;i<8;i++) min=Math.Min(min,V.Dot(current[i],normal));
        for (int i=0;i<8;i++)
        {
            current[i]+=push;
            if (V.Dot(current[i]-push,normal)<=min+.02f)
                current[i]=Floor.Platform(current[i],ref previous[i],push);
            else previous[i]+=push;
        }
        Fit();
        Origin=origin;
    }

    internal void KeepAboveGround()
    {
        if (!collisible) return;
        float lift=0;
        foreach (var corner in local) lift=Math.Max(lift,-Origin.Y-V.Transform(corner,Rotation).Y);
        Origin+=V.UnitY*lift;
    }

    internal void Step(float dt,SceneData scene)
    {
        V gravity=V.UnitY*(scene.Gravity*dt*dt);
        for (int i=0;i<8;i++)
        {
            V last=current[i];
            current[i]+=last-previous[i]-gravity;
            previous[i]=last;
        }
        if (held)
        {
            V grip=default;
            for (int i=0;i<8;i++) grip+=weights[i]*current[i];
            V correction=V.Clamp(target-grip,new V(-30),new V(30))*inverseWeight;
            for (int i=0;i<8;i++) current[i]+=weights[i]*correction;
        }
        foreach (var link in links) link.Solve(current);
        if (scene.Ground && collisible)
            for (int i=0;i<8;i++) Floor.Contact(ref current[i],ref previous[i]);
        Fit();
        if (scene.Ground && collisible) KeepAboveGround();
    }
}
