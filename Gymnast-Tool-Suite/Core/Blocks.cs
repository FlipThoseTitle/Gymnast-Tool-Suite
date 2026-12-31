namespace Gymnast_Tool_Suite.Core;

internal static class Blocks
{
    internal static V Size(Element cube) => new(cube.F("SizeX"), cube.F("SizeY"), cube.F("SizeZ"));
    internal static void Resize(Element cube, V size)
    {
        for (int i = 0; i < 3; i++) cube.Set("Size" + "XYZ"[i], Math.Max(.01f, size[i]));
    }
    internal static float Rise(Element block) => block.Type == "Trapezoid" ? block.F("Rise") : 0;

    // Scale the rectangular base independently of the inclined top. Ctrl scales
    // both end heights together instead, changing the rise-to-run ratio.
    internal static void Scale(Element block, V original, float rise, V factor, bool free)
    {
        var size = V.Max(new V(.01f), original * factor);
        if (block.Type == "Trapezoid")
        {
            float next = rise * (free ? size.Y / original.Y : size.X / original.X);
            size.Y = Math.Max(.005f, (original.Y - rise) * factor.Y) + next;
            block.Set("Rise", next);
        }
        Resize(block, size);
    }

    internal static Element Create(string name, V center, string type = "Cube")
    {
        var cube = new Element { Name = name, ["Type"] = type, ["Fixed"] = "1", ["Collisible"] = "1", Position = center };
        Resize(cube, new V(30));
        if (type == "Trapezoid") cube.Set("Rise", 15);
        return cube;
    }
    internal static readonly int[] Faces = [0,2,3,1, 4,5,7,6, 0,1,5,4, 2,6,7,3, 0,4,6,2, 1,3,7,5];
    internal static V Corner(int i, V size, float rise) => new V((i & 1)-.5f, ((i>>1)&1)-.5f, ((i>>2)&1)-.5f) * size
        - ((i & 3) == 2 ? V.UnitY * rise : V.Zero);

    // Intersect the mouse ray with the visible face in local space.
    internal static V Grip(Element block,System.Numerics.Quaternion rotation,V point,V ray)
    {
        var inverse = System.Numerics.Quaternion.Conjugate(rotation);
        V local = V.Transform(point,inverse), direction = V.Transform(ray,inverse);
        V half = Size(block)*.5f;
        float slope = Rise(block)/(2*half.X);
        float entry = float.NegativeInfinity;
        foreach (var normal in new V[] { V.UnitX,-V.UnitX,-V.UnitY,V.UnitZ,-V.UnitZ,new(-slope,1,0) })
        {
            float speed = V.Dot(direction,normal);
            if (speed >= -1e-6f) continue;
            float limit = normal.Y>0 ? half.Y-Rise(block)*.5f : V.Dot(V.Abs(normal),half);
            entry = Math.Max(entry,(limit-V.Dot(normal,local))/speed);
        }
        // Picking can land just outside a silhouette at subpixel precision.
        // Keep even a grazing ray on the actual body.
        var hit = V.Clamp(local+direction*entry,-half,half);
        hit.Y = Math.Min(hit.Y,half.Y+slope*(hit.X-half.X));
        return V.Transform(hit,rotation);
    }

    internal static Element[] Convert(Model model, Part part, Element cube)
    {
        var taken = model.Index().Keys.ToHashSet();
        var nodes = Enumerable.Range(0,8).Select(i => Element.Create(Model.Unique(taken, "Node-"),
            "Node", cube.Position + V.Transform(Corner(i, Size(cube), Rise(cube)),cube.Rotation))).ToArray();
        foreach (var pose in part.AllPoses)
        {
            if (!pose.Points.Remove(cube.Name,out var center)) continue;
            for (int i=0;i<nodes.Length;i++)
                pose.Points[nodes[i].Name] = center + V.Transform(Corner(i,Size(cube),Rise(cube)),pose.Rotation ?? cube.Rotation);
            pose.Rotation = null;
        }
        part.PhysicsStart = null;
        part.Items.Remove(cube);
        part.Items.AddRange(nodes);
        void Face(int a, int b, int c) => part.Items.Add(new Element
        {
            Name = Model.Unique(taken, "Triangle-"), ["Type"] = "Triangle",
            ["Node1"] = nodes[Faces[a]].Name, ["Node2"] = nodes[Faces[b]].Name, ["Node3"] = nodes[Faces[c]].Name
        });
        for (int i = 0; i < Faces.Length; i += 4) { Face(i,i+1,i+2); Face(i,i+2,i+3); }
        return nodes;
    }
}
