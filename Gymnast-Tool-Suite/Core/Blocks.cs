namespace Gymnast_Tool_Suite.Core;

internal static class Blocks
{
    internal static V Size(Element cube) => new(cube.F("SizeX"), cube.F("SizeY"), cube.F("SizeZ"));
    internal static void Resize(Element cube, V size)
    {
        for (int i = 0; i < 3; i++) cube.Set("Size" + "XYZ"[i], Math.Max(.01f, size[i]));
    }
    internal static Element Create(string name, V center)
    {
        var cube = new Element { Name = name, ["Type"] = "Cube", Position = center };
        Resize(cube, new V(30));
        return cube;
    }
    internal static readonly int[] Faces = [0,2,3,1, 4,5,7,6, 0,1,5,4, 2,6,7,3, 0,4,6,2, 1,3,7,5];
    internal static V Corner(int i, V size) => new V((i & 1)-.5f, ((i>>1)&1)-.5f, ((i>>2)&1)-.5f) * size;

    internal static Element[] Convert(Model model, Part part, Element cube)
    {
        var taken = model.Index().Keys.ToHashSet();
        var nodes = Enumerable.Range(0,8).Select(i => Element.Create(Model.Unique(taken, "Node-"),
            "Node", cube.Position + Corner(i, Size(cube)))).ToArray();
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
