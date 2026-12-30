using Assimp;
using Gymnast_Tool_Suite.Core;
using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using V = System.Numerics.Vector3;

namespace Gymnast_Tool_Suite.Desktop;

public static class MeshIO
{
    static AssimpContext CreateContext()
    {
        // Single-file builds extract native libraries outside the executable
        // directory. AssimpNetter uses its own loader, bypassing .NET probing.
        var library = Assimp.Unmanaged.AssimpLibrary.Instance;
        if (!library.IsLibraryLoaded && AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string directories)
        {
            var file = OperatingSystem.IsWindows() ? "assimp.dll" :
                OperatingSystem.IsMacOS() ? "libassimp.dylib" : "libassimp.so";
            foreach (var directory in directories.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (!Path.IsPathFullyQualified(directory)) continue;
                var path = Path.Combine(directory, file);
                if (!File.Exists(path)) continue;
                library.LoadLibrary(path);
                break;
            }
        }
        return new AssimpContext();
    }

    public static Part Read(string path)
    {
        using var ctx = CreateContext();
        var scene = ctx.ImportFile(path, PostProcessSteps.Triangulate | PostProcessSteps.JoinIdenticalVertices | PostProcessSteps.PreTransformVertices);
        Part part = new() { Name = Path.GetFileName(path) };
        int n = 0, t = 0, l = 0;
        foreach (var mesh in scene.Meshes)
        {
            var points = mesh.Vertices.Select(v => Element.Create("Node-" + (++n), "Node", v)).ToArray();
            part.Items.AddRange(points);
            foreach (var face in mesh.Faces)
            {
                var ix = face.Indices;
                if (ix.Count == 3) part.Items.Add(new() { Name = "Triangle-" + (++t), ["Type"] = "Triangle", ["Node1"] = points[ix[0]].Name, ["Node2"] = points[ix[1]].Name, ["Node3"] = points[ix[2]].Name });
                if (ix.Count == 2)
                {
                    var e = Element.Create("Edge-" + (++l), "Edge"); e["End1"] = points[ix[0]].Name; e["End2"] = points[ix[1]].Name;
                    e.Set("Length", V.Distance(points[ix[0]].Position, points[ix[1]].Position)); part.Items.Add(e);
                }
            }
        }
        if (n == 0) throw new InvalidDataException("No mesh vertices.");
        return part;
    }
    public static void Write(Model model, string path)
    {
        using var ctx = CreateContext();
        var scene = new Scene { RootNode = new Node("Scene") };
        scene.Materials.Add(new Material { Name = "Surface" });
        var mesh = new Mesh("Model", PrimitiveType.Triangle);
        var points = model.Positions(); var index = model.Index();
        foreach (var cube in model.Items.Where(x => x.Type == "Cube")) points.Remove(cube.Name);
        var ids = points.Keys.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i);
        mesh.Vertices.AddRange(points.Values);
        void Tri(int a, int b, int c) => mesh.Faces.Add(new Face([a, b, c]));
        foreach (var e in model.Items)
        {
            if (e.Type == "Triangle") Tri(ids[e["Node1"]], ids[e["Node2"]], ids[e["Node3"]]);
            if (e.Type != "Capsule") continue;
            var link = index[e["Edge"]];
            var a = points[link["End1"]]; var b = points[link["End2"]];
            var start = V.Lerp(a, b, e.F("Margin1")); var end = V.Lerp(b, a, e.F("Margin2"));
            if (V.Distance(start, end) < .0001f) continue;
            var dir = V.Normalize(end - start); var u = V.Normalize(V.Cross(dir, Math.Abs(dir.Y) < .95f ? V.UnitY : V.UnitX)); var v = V.Cross(dir, u);
            for (int j = 0; j < 6; j++)
            {
                float phi = (j < 3 ? j - 2 : j - 3) * MathF.PI / 4;
                float r = j < 3 ? e.F("Radius1") : e.F("Radius2", e.F("Radius1"));
                int offset = mesh.Vertices.Count;
                for (int i = 0; i < 8; i++)
                {
                    float angle = i * MathF.PI / 4;
                    mesh.Vertices.Add((j < 3 ? start : end) + r * (dir * MathF.Sin(phi) + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * MathF.Cos(phi)));
                    if (j == 0) continue;
                    int x = offset + i, y = offset + (i + 1) % 8;
                    if (j > 1) Tri(x - 8, y - 8, x);
                    if (j < 5) Tri(y - 8, y, x);
                }
            }
        }
        if (mesh.Faces.Count == 0)
        {
            mesh.PrimitiveType = PrimitiveType.Line;
            foreach (var e in model.Items.Where(x => x.Type == "Edge")) mesh.Faces.Add(new Face([ids[e["End1"]], ids[e["End2"]]]));
        }
        if (mesh.Faces.Count == 0) throw new InvalidDataException("Add faces or edges before mesh export.");
        scene.Meshes.Add(mesh); scene.RootNode.MeshIndices.Add(0);
        var fbx = path.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
        if (!ctx.ExportFile(scene, path, fbx ? "fbxa" : "objnomtl")) throw new IOException("Mesh export failed.");
    }
}
