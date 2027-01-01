using System.Text;
using System.Xml.Linq;
using System.Xml;
namespace Gymnast_Tool_Suite.Core;

public static class Formats
{
    public static Func<string,Part>? ReadMesh;
    public static Action<Model,string>? WriteMesh;
    static readonly string[] Sections=["Nodes","Edges","Figures"];
    public static Part Load(string path){
        if(!path.EndsWith(".xml",StringComparison.OrdinalIgnoreCase))return ReadMesh!(path);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        XElement root;
        try{root=XElement.Load(path);}
        catch(XmlException){
            var text=File.ReadAllText(path).Trim();
            if(text.StartsWith("<?xml"))text=text[(text.IndexOf("?>")+2)..];
            root=XElement.Parse("<Scene>"+text+"</Scene>");
        }
        if(Sections.Contains(root.Name.LocalName))root=new XElement("Scene",root);
        if(!root.Elements().Any(x=>Sections.Contains(x.Name.LocalName)))throw new InvalidDataException("Expected Nodes, Edges or Figures.");
        Part part=new(){Name=Path.GetFileName(path)};
        foreach(var group in root.Elements()){
            if(!Sections.Contains(group.Name.LocalName)){part.Extra.Add(group.ToString());continue;}
            foreach(var x in group.Elements()){
                var name=x.Name.LocalName;
                Element e=new(){Name=name,A=x.Attributes().ToDictionary(a=>a.Name.LocalName,a=>a.Value)};
                e.NormalizeAttributes();
                if(e.F("Mass")<0)throw new InvalidDataException("Negative mass · "+name);
                part.Items.Add(e);
            }
        }
        part.CheckRigDefaults();
        return part;
    }
    public static void Xml(IEnumerable<Part> parts,string path){
        var layers=parts.ToArray();
        var taken=layers.SelectMany(p=>p.Items).Select(e=>e.Name).ToHashSet();
        parts=layers.Select(p=>p.Primitive is {} block ? Blocks.Geometry(block,taken) : p).ToArray();
        var root=new XElement("Scene");
        foreach(var name in Sections)root.Add(new XElement(name,parts.SelectMany(p=>p.Items).Where(e=>e.Section==name)
            .Select(e=>new XElement(e.Name,e.A.Where(a=>!e.ObsoleteAttribute(a.Key)).Select(a=>new XAttribute(a.Key,a.Value))))));
        foreach(var extra in parts.SelectMany(p=>p.Extra))root.Add(XElement.Parse(extra));
        root.Save(path);
    }
    static (int Frames, int Nodes) Header(BinaryReader reader)
    {
        int frames = reader.ReadInt32();
        reader.ReadByte();
        int nodes = reader.ReadInt32();
        if (frames is < 1 or > 100001 || nodes <= 0 ||
            4L + frames * (5L + 12L * nodes) != reader.BaseStream.Length)
            throw new InvalidDataException("Invalid animation size or frame count.");
        reader.BaseStream.Position = 4;
        return (frames, nodes);
    }

    public static int AnimationNodes(string file)
    {
        using var reader = new BinaryReader(File.OpenRead(file));
        return Header(reader).Nodes;
    }

    // The base XML must fit in full. Map the remaining frame positions to
    // the second XML in declaration order, up to its node count.
    internal static Element[] AdditionalTracks(Part source, int remaining) =>
        source.Nodes.Take(remaining).ToArray();

    public static void Import(Part part, string file, Part? extra = null, int? expected = null)
    {
        using var reader = new BinaryReader(File.OpenRead(file));
        var (frames, width) = Header(reader);
        var first = part.Nodes.ToArray();
        var second = extra == null ? Array.Empty<Element>() : AdditionalTracks(extra, width - first.Length);
        if (expected != null && width != expected || first.Length == 0 ||
            width < first.Length || extra == part || extra != null && second.Length == 0)
            throw new InvalidDataException("Animation does not contain the required nodes.");
        SortedList<int, Pose> primary = new(frames), secondary = new();
        for (int i = 0; i < frames; i++)
        {
            Pose pose = new() { Flag = reader.ReadByte() };
            Pose? other = extra == null ? null : new() { Flag = pose.Flag };
            if (reader.ReadInt32() != width) throw new InvalidDataException("Node count mismatch at frame " + i);
            for (int j = 0; j < width; j++)
            {
                V point = new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
                    throw new InvalidDataException("Invalid coordinate at frame " + i);
                // Consume the center slot without making it an animation track.
                if (j < first.Length)
                {
                    if (first[j].Type != "CenterOfMass") pose.Points.Add(first[j].Name,point);
                }
                else if (j - first.Length < second.Length && second[j - first.Length].Type != "CenterOfMass")
                    other!.Points.Add(second[j - first.Length].Name,point);
            }
            primary.Add(i, pose);
            if (other != null) secondary.Add(i, other);
        }
        part.Fulcrums.Clear();
        part.Keys = primary; part.Samples.Clear();
        part.Layer = true;
        if (extra != null) { extra.Fulcrums.Clear(); extra.Keys = secondary; extra.Samples.Clear(); extra.Layer = true; }
    }
    public static void Export(Model model, Part part, string path, Action<Dictionary<string,V>>? constrain = null)
    {
        Dictionary<string,V> Frame(int frame)
        {
            var positions = model.Positions(frame);
            if (part.Stored(frame) is { } pose)
                foreach (var node in part.Nodes)
                    if (node.Type != "MacroNode" && pose.Points.TryGetValue(node.Name, out var point))
                        positions[node.Name] = point;
            if (part.Interpolating(frame)) constrain?.Invoke(positions);
            model.UpdateCenters(positions);
            return positions;
        }
        WriteAnimation(part, path, part.LastFrame + 1, Frame);
    }

    internal static void WriteAnimation(Part part, string path, int count, Func<int,Dictionary<string,V>> sample,
        Func<int,System.Numerics.Quaternion>? rotation = null)
    {
        var block=part.Primitive;
        var nodes = (block==null ? part : Blocks.Geometry(block,[])).Nodes.ToArray();
        var corners = block==null ? null : Enumerable.Range(0,8)
            .Select(i=>Blocks.Corner(i,Blocks.Size(block),Blocks.Rise(block))).ToArray();
        if (nodes.Length == 0 || count <= 0) throw new InvalidDataException("Key a pose on this XML layer first.");
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(count);
        for (int i = 0; i < count; i++)
        {
            writer.Write(part.ExportFlag(i));
            writer.Write(nodes.Length);
            var positions = sample(i);
            var orientation=block==null ? default : rotation?.Invoke(i) ?? part.RotationAt(i);
            for (int j=0;j<nodes.Length;j++)
            {
                var v = block==null ? positions[nodes[j].Name]
                    : positions[block.Name]+V.Transform(corners![j],orientation);
                writer.Write(v.X); writer.Write(v.Y); writer.Write(v.Z);
            }
        }
    }
    public static void Atomic(string path,Action<string> save){
        var temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid()+Path.GetExtension(path));
        try{save(temp);File.Move(temp,path,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
