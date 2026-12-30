global using System;
global using System.IO;
global using System.Linq;
global using System.Collections.Generic;
global using System.Globalization;
global using V = System.Numerics.Vector3;
global using Gymnast_Tool_Suite.Core;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml;

namespace Gymnast_Tool_Suite.Core;

public class Element
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> A { get; set; } = [];
    public string this[string key] { get => A.GetValueOrDefault(key, ""); set => A[key] = value; }
    [JsonIgnore] public string Type => this["Type"];
    [JsonIgnore] public bool Point => Type is "Node" or "MacroNode" or "CenterOfMass" || A.ContainsKey("X");
    [JsonIgnore] public string Section => Point ? "Nodes" : Type is "Edge" or "Muscle" ? "Edges" : "Figures";
    public float F(string key, float fallback = 0) => float.TryParse(this[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : fallback;
    public void Set(string k, float v) => this[k] = v.ToString("R", CultureInfo.InvariantCulture);
    [JsonIgnore] public V Position { get => new(F("X"), F("Y"), F("Z")); set { Set("X", value.X); Set("Y", value.Y); Set("Z", value.Z); } }
    public static bool ObsoleteAttribute(string name) => name is "MC" or "PinFixed" or "Passive";
    public void RemoveObsoleteAttributes()
    {
        foreach (var key in A.Keys.Where(ObsoleteAttribute).ToArray()) A.Remove(key);
    }
    public static bool Reference(string k) => k is "Edge" or "Node" or "End1" or "End2" or "Node1" or "Node2" or "Node3" || k.StartsWith("ChildNode") || k.StartsWith("SubNode") && k != "SubNodesCount";
    public void SetChildren(Element[] children)
    {
        if (children.Length > 4 || children.Distinct().Count() != children.Length ||
            children.Any(n => n == this || n.Type != "Node")) throw new InvalidDataException("Choose up to four different nodes.");
        foreach (var key in A.Keys.Where(k => k == "NodesCount" || k.StartsWith("ChildNode") || k.StartsWith("LCC")).ToArray())
            A.Remove(key);
        if (Type != "MacroNode") return;
        Set("NodesCount", children.Length);
        for (int i = 0; i < children.Length; i++)
        {
            this["ChildNode" + (i + 1)] = children[i].Name;
            Set("LCC" + (i + 1), 1f / children.Length);
        }
    }

    public void Remap(Dictionary<string, string> map)
    {
        foreach (var key in A.Keys.Where(Reference).ToArray()) if (map.TryGetValue(this[key], out var n)) this[key] = n;
    }
    public static Element Create(string name, string type, V pos = default)
    {
        var e = new Element { Name = name, ["Type"] = type };
        if (type == "Node")
        {
            e.Position = pos; e["Mass"] = "0.1"; e["Fixed"] = e["Cloth"] = e["Rank"] = "0";
            e["Visible"] = e["Collisible"] = "1";
        }
        return e;
    }
}
public class Pose
{
    public byte Flag { get; set; }
    public Dictionary<string, V> Points { get; set; } = [];
}
public class Part
{
    public string Name { get; set; } = "Untitled.xml";
    public List<Element> Items { get; set; } = [];
    public List<string> Extra { get; set; } = [];
    public string? Anchor { get; set; }
    public Dictionary<string, V> Offsets { get; set; } = [];
    public bool Layer { get; set; }
    public SortedList<int, Pose> Keys { get; set; } = [];
    [JsonIgnore] public bool IsPlaceholder => Name == "Untitled.xml" && Items.Count == 0 && !Layer && Keys.Count == 0 && Extra.Count == 0 && Anchor == null;
    [JsonIgnore] public IEnumerable<Element> Nodes => Items.Where(e => e.Point);
    public void Key(int frame)
    {
        Keys[frame] = new() { Flag = Keys.GetValueOrDefault(frame)?.Flag ?? 0, Points = Nodes.ToDictionary(e => e.Name, e => e.Position) };
        Layer = true;
    }
    public void Sample(int frame, Dictionary<string, V> output)
    {
        if (Keys.Count == 0) return;
        if (!Keys.TryGetValue(frame, out var left))
        {
            // Find neighboring keys in logarithmic time even on long, sparse clips.
            int lo = 0, hi = Keys.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (Keys.Keys[mid] < frame) lo = mid + 1; else hi = mid;
            }
            left = Keys.Values[Math.Max(0, lo - 1)];
            if (lo > 0 && lo < Keys.Count)
            {
                var right = Keys.Values[lo];
                float amount = (frame - Keys.Keys[lo - 1]) / (float)(Keys.Keys[lo] - Keys.Keys[lo - 1]);
                foreach (var (name, p) in left.Points) output[name] = V.Lerp(p, right.Points.GetValueOrDefault(name, p), amount);
                return;
            }
        }
        foreach (var (name, p) in left.Points) output[name] = p;
    }
}
public class Model
{
    public string Name { get; set; } = "Model 1";
    public List<Part> Parts { get; set; } = [new()];
    [JsonIgnore] public IEnumerable<Element> Items => Parts.SelectMany(p => p.Items);
    public Dictionary<string, Element> Index() => Items.ToDictionary(e => e.Name);
    public static string Unique(HashSet<string> taken, string prefix)
    {
        for (int i = 1; ; i++) if (taken.Add(prefix + i)) return prefix + i;
    }
    public void Attach(Part part, Element anchor)
    {
        if (anchor.Type != "Node" || !Parts.Any(p => p.Anchor == null && p != part && p.Items.Contains(anchor)) ||
           Parts.Any(p => part.Nodes.Any(n => n.Name == p.Anchor)) || part.Nodes.Any(n => n.Type != "Node") || part.Keys.Count != 0)
            throw new InvalidDataException("Choose an unanimated group of ordinary nodes and a separate, unbound anchor.");
        part.Anchor = anchor.Name;
        part.Offsets = part.Nodes.ToDictionary(n => n.Name, n => n.Position - anchor.Position);
    }
    public void Merge(Part p)
    {
        var taken = Items.Select(e => e.Name).ToHashSet();
        foreach (var e in p.Items) if (!taken.Add(e.Name)) throw new InvalidDataException($"Name conflict in {Name} · {e.Name}");
        Parts.Add(p);
    }
    public void Rename(Element e, string name)
    {
        XmlConvert.VerifyNCName(name);
        if (Items.Any(x => x != e && x.Name == name)) throw new InvalidDataException("Name already used in this model.");
        var map = new Dictionary<string, string> { { e.Name, name } };
        foreach (var p in Parts)
        {
            if (p.Anchor == e.Name) p.Anchor = name;
            if (p.Offsets.Remove(e.Name, out var offset)) p.Offsets[name] = offset;
        }
        foreach (var x in Items) x.Remap(map);
        foreach (var pose in Parts.SelectMany(p => p.Keys.Values)) if (pose.Points.Remove(e.Name, out var v)) pose.Points[name] = v;
        e.Name = name;
    }
    public Dictionary<string, V> Positions(int frame = -1) => Positions(frame, new());

    Dictionary<string, V> Positions(int frame, Dictionary<string, V> d)
    {
        d.Clear();
        foreach (var part in Parts)
            foreach (var node in part.Items)
                if (node.Point) d.Add(node.Name, node.Position);
        if (frame >= 0) foreach (var p in Parts) p.Sample(frame, d);
        foreach (var p in Parts) if (p.Anchor != null && d.TryGetValue(p.Anchor, out var anchor))
        {
            foreach (var (key, offset) in p.Offsets) if (d.ContainsKey(key)) d[key] = anchor + offset;
        }
        if (Items.Any(n => n.Type == "MacroNode"))
        {
            var keyed = frame < 0 ? null : Parts.Where(p => p.Keys.Count > 0)
                .SelectMany(p => p.Nodes).Where(n => n.Type == "MacroNode").ToHashSet();
            FollowChildren(d, keyed);
        }
        return d;
    }

    // Use child displacement so a macro keeps its placement even with one
    // child. An explicit drag or animation key takes priority for that point.
    void FollowChildren(Dictionary<string, V> positions, HashSet<Element>? explicitPoints)
    {
        var nodes = Items.Where(n => n.Point).ToDictionary(n => n.Name);
        HashSet<Element> visiting = [], resolved = [];
        V Evaluate(Element node)
        {
            V point = positions[node.Name];
            if (node.Type != "MacroNode" || resolved.Contains(node)) return point;
            if (visiting.Count > 512 || !visiting.Add(node))
                throw new InvalidDataException("Invalid MacroNode chain at " + node.Name);
            bool follow = explicitPoints?.Contains(node) != true && node.F("Fixed") == 0;
            for (int i = 1; i <= node.F("NodesCount"); i++)
            {
                if (!nodes.TryGetValue(node["ChildNode" + i], out var child)) { point = positions[node.Name]; break; }
                V delta = Evaluate(child) - child.Position;
                if (follow) point += delta * node.F("LCC" + i);
            }
            visiting.Remove(node);
            resolved.Add(node);
            return positions[node.Name] = point;
        }
        foreach (var node in nodes.Values)
            if (node.Type == "MacroNode") Evaluate(node);
    }

    public Dictionary<string, V> Apply(int frame = -1) => Apply(frame, new());

    // The preview reuses its own position buffer. Public callers still receive snapshots.
    internal Dictionary<string, V> Apply(int frame, Dictionary<string, V> buffer)
    {
        var d = Positions(frame, buffer);
        foreach (var part in Parts)
            foreach (var n in part.Items)
            {
                if (!n.Point) continue;
                var before = n.Position;
                var after = d[n.Name];
                if (before.X != after.X) n.Set("X", after.X);
                if (before.Y != after.Y) n.Set("Y", after.Y);
                if (before.Z != after.Z) n.Set("Z", after.Z);
            }
        return d;
    }
    public HashSet<Element> Vertices(IEnumerable<Element> selection)
    {
        var index = Index(); HashSet<Element> result = [];
        void Add(Element e)
        {
            if (e.Point) { result.Add(e); return; }
            foreach (var k in new[] { "End1", "End2", "Node1", "Node2", "Node3", "Node" })
                if (index.GetValueOrDefault(e[k]) is { Point: true } p) result.Add(p);
            if (index.GetValueOrDefault(e["Edge"]) is { Type: "Edge" } link && link != e)
                foreach (var k in new[] { "End1", "End2" }) if (index.GetValueOrDefault(link[k]) is { Point: true } p) result.Add(p);
        }
        foreach (var e in selection) Add(e);
        return result;
    }
    public void Transform(HashSet<Element> chosen, Func<V, V> transform, bool free, Element? pivot = null)
    {
        var idx = Index();
        var edges = Items.Where(e => e.Type == "Edge" && idx.ContainsKey(e["End1"]) && idx.ContainsKey(e["End2"]))
            .Select(e => (a: idx[e["End1"]], b: idx[e["End2"]], length: e.F("Length"), locked: e.F("Fixed") != 0)).ToList();
        var locked = Items.Where(e => e.F("Fixed") != 0).ToHashSet();
        foreach (var e in edges.Where(e => e.locked)) { locked.Add(e.a); locked.Add(e.b); }
        foreach (var part in Parts.Where(p => p.Anchor != null)) locked.UnionWith(part.Nodes);
        if (pivot != null && chosen.Contains(pivot)) locked.Add(pivot);
        var moving = chosen.Except(locked).ToHashSet();
        if (moving.Count == 0) return;
        var pos = idx.Values.Where(e => e.Point).ToDictionary(e => e, e => e.Position);
        foreach (var p in moving) pos[p] = transform(pos[p]);
        if (!free)
        {
            var links = edges.Where(e => pos.ContainsKey(e.a) && pos.ContainsKey(e.b) && e.a != e.b && e.length > 0)
                .Select(e => new Constraints.Link(e.a, e.b, e.length)).ToArray();
            Constraints.Solve(pos, links, moving, locked);
        }
        if (pos.Keys.Any(n => n.Type == "MacroNode"))
        {
            var points = pos.ToDictionary(pair => pair.Key.Name, pair => pair.Value);
            FollowChildren(points, moving);
            foreach (var node in pos.Keys.Where(n => n.Type == "MacroNode")) pos[node] = points[node.Name];
        }
        foreach (var (e, p) in pos) if (e.Position != p) e.Position = p;
        Apply();
    }
}
public class SceneData
{
    public List<Model> Models { get; set; } = [new()];
    public int Frame { get; set; }
    public int End { get; set; } = 99;
    public const int DefaultFps = 20;
    public int Fps { get; set; } = DefaultFps;
    static readonly JsonSerializerOptions options = new() { IncludeFields = true };
    public string Save() => JsonSerializer.Serialize(this, options);
    public static SceneData Read(string text)
    {
        var s = JsonSerializer.Deserialize<SceneData>(text, options) ?? throw new InvalidDataException();
        if (!text.Contains("\"Models\"") || s.Models.Count == 0 || s.End < 0 || s.Fps is < 1 or > 240) throw new InvalidDataException("Invalid GTS scene.");
        foreach (var m in s.Models)
        {
            foreach (var item in m.Items) item.RemoveObsoleteAttributes();
            _ = m.Parts.First(); m.Index(); m.Positions();
        }
        return s;
    }
}
