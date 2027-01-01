using System.Threading;

namespace Gymnast_Tool_Suite.Core;

// Work only on a private scene snapshot. No live animation or viewport buffers
// are touched until the user accepts the entire interval.
internal sealed record AutoPhysicsPass(int First, Dictionary<string,V>[] Contacts,
    Dictionary<string,V>[]? Motion, int Conflict = -1, string? Trouble = null)
{
    internal sealed record Options(int From,int To,float Strength,bool Correct,bool Smooth,
        bool Rotate,bool Secondary,HashSet<string> Selection);

    internal static AutoPhysicsPass Run(string data,int owner,int layer,Options? options,CancellationToken token)
    {
        var scene = SceneData.Read(data);
        var model = scene.Models[owner];
        var part = model.Parts[layer];
        int first = part.FirstFrame;
        int length = part.LastFrame-first+1;
        var input = new Dictionary<string,V>[length];
        var blocks = new BlockContacts(scene,model);
        var floor = scene.Ground ? Floor.Contacts(model.Items) : null;
        var shapes = scene.Models.SelectMany(m => m.Parts).Where(p => p.Primitive != null).ToArray();
        void Surfaces(int frame)
        {
            foreach (var shape in shapes)
            {
                var box = shape.Primitive!;
                var positions = new Dictionary<string,V>();
                shape.Sample(frame,positions);
                if (positions.TryGetValue(box.Name,out var point)) box.Position = point;
                box.Rotation = shape.RotationAt(frame);
            }
        }
        for (int i=0; i<length; i++)
        {
            token.ThrowIfCancellationRequested();
            int frame = first+i;
            var pose = input[i] = model.Positions(frame);
            if (options is { } rangeCheck && frame>=rangeCheck.From && frame<=rangeCheck.To &&
                floor!=null && part.Nodes.Any(n=>n.Type=="Node" && floor.Contains(n.Name) &&
                    n.Name is not ("Camera" or "DetectorH" or "DetectorV") && pose[n.Name].Y < -30))
                throw new InvalidDataException($"Frame {frame} is below the floor. Move the rig up or turn off Ground Collision.");
            if (part.Interpolating(frame))
            {
                Surfaces(frame);
                PoseConstraints.Solve(model,pose,null,floor,blocks);
            }
        }
        var touching = new bool[length];
        var pins = FulcrumContacts.Detect(scene,model,part,first,input,part.AutoFulcrums,token,touching);
        if (options is not { } o) return new(first,pins,null);
        var range = new Range(o.From-first,o.To-first+1);
        var source = input[range];
        var anchors = pins[range];
        var output = AutoCorrection.Solve(model,part,source,anchors,scene.Fps,scene.Gravity,
            o.Strength,o.Correct,o.Smooth,o.Rotate,o.Secondary,o.Selection,token,touching[range],o.From);
        var nodes = part.Nodes.Where(n => n.F("Fixed")==0 &&
            n.Name is not ("Camera" or "DetectorH" or "DetectorV")).ToArray();
        var centers = nodes.Where(n=>n.Type=="CenterOfMass").Select(marker =>
        {
            var children = marker.A.Where(a=>a.Key.StartsWith("ChildNode",StringComparison.Ordinal))
                .Select(a=>a.Value).ToHashSet();
            var group = part.Nodes.Where(n=>n.Type=="Node" && children.Contains(n.Name) && n.F("Mass",1)>0)
                .Select(n=>(n.Name,Mass:n.F("Mass",1))).ToArray();
            return (marker.Name,group,total:group.Sum(p=>p.Mass));
        }).Where(c=>c.total>0).ToArray();
        var edges = part.Items.Where(e => e.Type == "Edge" && e.F("Length")>0 &&
            source[0].ContainsKey(e["End1"]) && source[0].ContainsKey(e["End2"])).ToArray();
        int conflict = -1;
        string? trouble = null;
        for (int i=0;i<output.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var pose = output[i];
            var before = source[i];
            if (o.Strength == 0 || !nodes.Any(n => pose[n.Name]!=before[n.Name])) continue;
            Surfaces(o.From+i);
            var mobile = nodes.Where(n => !o.Correct || !anchors[i].ContainsKey(n.Name)).ToHashSet();
            float Error(Element edge,Dictionary<string,V> p) =>
                Math.Abs(V.Distance(p[edge["End1"]],p[edge["End2"]])-edge.F("Length"));
            bool Invalid(Element e) => Error(e,pose)>Math.Max(.1f,Error(e,before)+.05f);
            var goal = new Dictionary<string,V>(pose);
            for (int pass=0;pass<4;pass++)
            {
                PoseConstraints.Solve(model,pose,before,floor,blocks,movable:mobile);
                model.FollowChildren(pose);
                if (!edges.Any(Invalid)) break;
            }
            // Retain an authored hand shape if the XML rest lengths pull its
            // dependent points apart. Never loosen validation or drop a manual pin.
            if (edges.Any(Invalid) && part.Stored(o.From+i)!=null && part.Nodes.Any(n=>n.Type=="MacroNode"))
            {
                pose = output[i] = goal;
                for (int pass=0;pass<3;pass++)
                {
                    PoseConstraints.Solve(model,pose,before,floor,blocks,movable:mobile,preserveSample:true);
                    model.FollowChildren(pose);
                    if (!edges.Any(Invalid)) break;
                }
            }
            // Follow the actual body displacement after limb correction while
            // retaining any offset authored on the center control.
            foreach (var c in centers)
            {
                V movement = default;
                foreach (var (name,mass) in c.group) movement += mass*(pose[name]-before[name]);
                pose[c.Name] = before[c.Name]+movement/c.total;
            }
            foreach (var node in nodes)
                if (!float.IsFinite(pose[node.Name].LengthSquared()))
                    throw new InvalidDataException($"Check the pose at frame {o.From+i}.");
            if (conflict<0 && edges.FirstOrDefault(Invalid) is {} bad)
            {
                conflict = o.From+i;
                trouble = anchors[i].ContainsKey(bad["End2"]) ? bad["End2"] : bad["End1"];
            }
        }
        // Re-evaluate dependent XMLs against the corrected anchors, just as
        // playback does after applying the active layer's keys.
        foreach (var pose in output) model.FollowAttachments(pose);
        return new(first,pins,output,conflict,trouble);
    }
}
