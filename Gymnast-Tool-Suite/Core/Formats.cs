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
        HashSet<string> names=[];
        foreach(var group in root.Elements()){
            if(!Sections.Contains(group.Name.LocalName)){part.Extra.Add(group.ToString());continue;}
            foreach(var x in group.Elements()){
                var name=x.Name.LocalName;
                if(!names.Add(name))name=Model.Unique(names,name+"-");
                Element e=new(){Name=name,A=x.Attributes().ToDictionary(a=>a.Name.LocalName,a=>a.Value)};
                if(e.F("Mass")<0)throw new InvalidDataException("Negative mass · "+name);
                part.Items.Add(e);
            }
        }
        return part;
    }
    public static void Xml(IEnumerable<Part> parts,string path){
        var root=new XElement("Scene");
        foreach(var name in Sections)root.Add(new XElement(name,parts.SelectMany(p=>p.Items).Where(e=>e.Section==name)
            .Select(e=>new XElement(e.Name,e.A.Select(a=>new XAttribute(a.Key,a.Value))))));
        foreach(var extra in parts.SelectMany(p=>p.Extra))root.Add(XElement.Parse(extra));
        root.Save(path);
    }
    public static void Import(Part part,string file){
        using var stream=File.OpenRead(file);using var reader=new BinaryReader(stream);
        var nodes=part.Nodes.ToArray();
        int count=reader.ReadInt32();
        if(count<=0||nodes.Length==0||4L+count*(5L+12L*nodes.Length)!=stream.Length)
            throw new InvalidDataException($"Animation size does not match {nodes.Length} nodes. Select the source XML layer.");
        SortedList<int,Pose> keys=[];
        for(int i=0;i<count;i++){
            Pose pose=new(){Flag=reader.ReadByte()};
            if(reader.ReadInt32()!=nodes.Length)throw new InvalidDataException("Node count mismatch at frame "+i);
            foreach(var node in nodes){
                V p=new(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());
                if(!float.IsFinite(p.X)||!float.IsFinite(p.Y)||!float.IsFinite(p.Z))throw new InvalidDataException("Invalid coordinate.");
                pose.Points.Add(node.Name,p);
            }
            keys.Add(i,pose);
        }
        part.Keys=keys;part.Layer=true;
    }
    public static void Export(Model model,Part part,string path){
        var nodes=part.Nodes.ToArray();
        if(nodes.Length==0||part.Keys.Count==0)throw new InvalidDataException("Key a pose on this XML layer first.");
        using var writer=new BinaryWriter(File.Create(path));
        int count=part.Keys.Last().Key+1;
        writer.Write(count);
        for(int i=0;i<count;i++){
            var pose=part.Keys.GetValueOrDefault(i);
            writer.Write(pose?.Flag??(byte)0);writer.Write(nodes.Length);
            var d=model.Positions(i);
            foreach(var e in nodes){
                var v=pose?.Points.GetValueOrDefault(e.Name,d[e.Name])??d[e.Name];
                writer.Write(v.X);writer.Write(v.Y);writer.Write(v.Z);
            }
        }
    }
    public static void Atomic(string path,Action<string> save){
        var temp=Path.Combine(Path.GetDirectoryName(path)!,Guid.NewGuid()+Path.GetExtension(path));
        try{save(temp);File.Move(temp,path,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
