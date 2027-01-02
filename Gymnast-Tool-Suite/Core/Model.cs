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
using System.Numerics;

namespace Gymnast_Tool_Suite.Core;

public class Element
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> A { get; set; } = [];
    public string this[string key] { get => A.GetValueOrDefault(key, ""); set => A[key] = value; }
    [JsonIgnore] public string Type => this["Type"];
    [JsonIgnore] public bool SegmentControl => Type == "MacroNode" && Name.StartsWith("MacroSegment-Node", StringComparison.Ordinal);
    [JsonIgnore] public bool Point => Type is "Node" or "MacroNode" or "CenterOfMass" || A.ContainsKey("X");
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Quaternion? Orientation { get; set; }
    [JsonIgnore] public Quaternion Rotation
    {
        get => Orientation ?? Quaternion.Identity;
        set => Orientation = value.IsIdentity ? null : value;
    }
    [JsonIgnore] public bool IsBlock => Type is "Cube" or "Trapezoid";
    [JsonIgnore] public string Section => IsBlock ? "Blocks" : Point ? "Nodes" : Type is "Edge" or "Muscle" ? "Edges" : "Figures";
    public float F(string key, float fallback = 0) => float.TryParse(this[key], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : fallback;
    public void Set(string k, float v) => this[k] = v.ToString("R", CultureInfo.InvariantCulture);
    [JsonIgnore] public V Position { get => new(F("X"), F("Y"), F("Z")); set { Set("X", value.X); Set("Y", value.Y); Set("Z", value.Z); } }
    public bool ObsoleteAttribute(string name) =>
        name.Equals("Iterations", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Force", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Selectable", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("Weak", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("DoubleSided", StringComparison.OrdinalIgnoreCase) ||
        Type == "Triangle" && name.Equals("Shading", StringComparison.OrdinalIgnoreCase) ||
        name is "MC" or "PinFixed" or "Passive" or "WithSign" or "Tension" or "MinLength" or "MaxLength" ||
        name.StartsWith("SubNode",StringComparison.Ordinal);
    public void SetCloth(bool enabled)
    {
        this["Cloth"] = enabled ? "1" : "0";
        if (enabled) A.TryAdd("Attenuation", "0");
        else A.Remove("Attenuation");
    }
    public void NormalizeAttributes()
    {
        foreach (var key in A.Keys.Where(ObsoleteAttribute).ToArray()) A.Remove(key);
        if (bool.TryParse(this["Cloth"], out bool cloth)) this["Cloth"] = cloth ? "1" : "0";
        if (this["Cloth"] == "1") SetCloth(true);
    }
    public static bool Reference(string k) => k is "Edge" or "Node" or "End1" or "End2" or "Node1" or "Node2" or "Node3" || k.StartsWith("ChildNode");
    // An editor-only remainder keeps a dragged point movable when its children
    // cannot span 3D space. XML imports always start with the supplied LCCs.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public V MacroOffset { get; set; }

    internal void PlaceMacro(V target, ReadOnlySpan<V> children)
    {
        if (children.Length == 4)
        {
            // Four noncoplanar points can represent the edit in XML directly.
            var a = children[0] - children[3];
            var b = children[1] - children[3];
            var c = children[2] - children[3];
            var d = target - children[3];
            float volume = V.Dot(a, V.Cross(b, c));
            if (MathF.Abs(volume) > 1e-5f * a.Length() * b.Length() * c.Length())
            {
                float x = V.Dot(d, V.Cross(b, c)) / volume;
                float y = V.Dot(a, V.Cross(d, c)) / volume;
                float z = V.Dot(a, V.Cross(b, d)) / volume;
                Set("LCC1", x); Set("LCC2", y); Set("LCC3", z); Set("LCC4", 1 - x - y - z);
                MacroOffset = default;
                return;
            }
        }
        V weighted = default;
        for (int i = 0; i < children.Length; i++) weighted += children[i] * F("LCC" + (i + 1));
        MacroOffset = target - weighted;
    }

    internal void ChangeNodeType(string type, Element[]? children = null)
    {
        if (Type == type) return;
        this["Type"] = type;
        SetChildren(children ?? []);
    }

    internal bool AcceptsChild(Element n) => n.Type == "Node" || Type == "CenterOfMass" && n.Type == "MacroNode";

    public void SetChildren(Element[] children)
    {
        if (children.Distinct().Count() != children.Length ||
            children.Any(n => n == this || !AcceptsChild(n))) throw new InvalidDataException("Choose distinct eligible nodes.");
        foreach (var key in A.Keys.Where(k => k == "NodesCount" || k.StartsWith("ChildNode") || k.StartsWith("LCC")).ToArray())
            A.Remove(key);
        MacroOffset = default;
        if (Type is not ("MacroNode" or "CenterOfMass")) return;
        Set("NodesCount", children.Length);
        for (int i = 0; i < children.Length; i++)
        {
            this["ChildNode" + (i + 1)] = children[i].Name;
            if (Type == "MacroNode") Set("LCC" + (i + 1), 1f / children.Length);
        }
        if (Type == "MacroNode" && children.Length > 0) PlaceMacro(Position, children.Select(n => n.Position).ToArray());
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
public enum Interpolation { Step, Linear, Bezier, Fixed }

internal static class InterpolationExtensions
{
    internal static string Label(this Interpolation curve) => curve switch
    {
        Interpolation.Bezier => "Bézier",
        _ => curve.ToString()
    };
}
public class Pose
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RecoveredCurve { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CurveGuard { get; set; }
    public Interpolation Curve { get; set; }
    public byte Flag { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Quaternion? Rotation { get; set; }
    public Dictionary<string, V> Points { get; set; } = [];
}
internal sealed record RagdollPose(int Frame, Dictionary<string,V> Points);
public readonly record struct BlockTransform(V Position, Quaternion Rotation);

public partial class Part
{
    // A partial bake must restart at the original pose even after scrubbing.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BlockTransform? PhysicsStart { get; set; }
    public string Name { get; set; } = "Untitled.xml";
    public List<Element> Items { get; set; } = [];
    public List<string> Extra { get; set; } = [];
    public string? Anchor { get; set; }
    public Dictionary<string, V> Offsets { get; set; } = [];
    public bool Layer { get; set; }
    public SortedList<int, Pose> Keys { get; set; } = [];
    // Frame-local overrides: true plants a node, false releases an automatic contact.
    public Dictionary<int,Dictionary<string,bool>> Fulcrums { get; set; } = [];
    public bool AutoFulcrums { get; set; }
    public bool RigDefaultsChecked { get; set; }
    internal void CheckRigDefaults()
    {
        // Discard obsolete center tracks in legacy scenes.
        foreach (var center in Nodes.Where(n => n.Type == "CenterOfMass"))
            foreach (var pose in AllPoses) pose.Points.Remove(center.Name);
        if (RigDefaultsChecked) return;
        RigDefaultsChecked = true;
        var names = Nodes.Select(n => n.Name).ToHashSet();
        if (!names.IsSupersetOf(["NPivot","NPelvisF","Camera","DetectorH","DetectorV","COM","NHip_1","NHip_2"])) return;
        foreach (var node in Nodes)
        {
            if (node.Name is "Camera" or "DetectorH" or "DetectorV") node.Set("Mass",0);
            else if (node.Name.Split('_')[0] is "NToe" or "NToeTip" or "NToeS" or "NHeel" or "NAnkle"
                or "NWrist" or "NKnuckles" or "NKnucklesS" or "NFingertips") node.Set("Collisible",1);
        }
    }
    [JsonIgnore] public bool IsPlaceholder => Name == "Untitled.xml" && Items.Count == 0 && !Layer && Keys.Count == 0 && Extra.Count == 0 && Anchor == null;
    [JsonIgnore] public IEnumerable<Element> Nodes => Items.Where(e => e.Point && !e.IsBlock);
    [JsonIgnore] public Element? Primitive => Items.Count == 1 && Items[0].IsBlock ? Items[0] : null;
    [JsonIgnore] internal IEnumerable<Element> Tracks => Primitive != null ? Items : Nodes.Where(n => n.Type != "CenterOfMass");

    internal Quaternion RotationAt(int frame)
    {
        var fallback = Primitive?.Rotation ?? Quaternion.Identity;
        if (Stored(frame)?.Rotation is { } stored) return stored;
        if (Keys.Count == 0) return fallback;
        int i = LeftIndex(frame);
        if (i < 0) return Keys.Values[0].Rotation ?? fallback;
        var left = Keys.Values[i];
        var start = left.Rotation ?? fallback;
        if (i+1 == Keys.Count || left.Curve is Interpolation.Step or Interpolation.Fixed) return start;
        float t = (float)(frame-Keys.Keys[i])/(Keys.Keys[i+1]-Keys.Keys[i]);
        if (left.Curve == Interpolation.Bezier) t = t*t*(3-2*t);
        return Quaternion.Slerp(start,Keys.Values[i+1].Rotation ?? start,t);
    }

    public HashSet<int> Ragdoll { get; set; } = [];
    public void Key(int frame)
    {
        if (!Tracks.Any()) return;
        int left = LeftIndex(frame);
        PutKey(frame, new()
        {
            Curve = Samples.GetValueOrDefault(frame)?.Curve ?? (left < 0 ? Interpolation.Step : Keys.Values[left].Curve),
            Flag = Keys.GetValueOrDefault(frame)?.Flag ?? 1,
            Rotation = Primitive?.Rotation,
            Points = Tracks.ToDictionary(e => e.Name, e => e.Position)
        });
        Layer = true;
    }
    public int LeftIndex(int frame)
    {
        int lo = 0, hi = Keys.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Keys.Keys[mid] <= frame) lo = mid + 1; else hi = mid;
        }
        return lo - 1;
    }

    // Sampling extends endpoint poses for display. Only a real track at this
    // frame or a deliberately interpolated span may take control from cloth.
    internal bool Drives(string name, int frame)
    {
        if (Stored(frame) is { } pose) return pose.Points.ContainsKey(name);
        int i = LeftIndex(frame);
        return i >= 0 && i + 1 < Keys.Count && Keys.Values[i].Curve != Interpolation.Step &&
            Keys.Values[i].Points.ContainsKey(name) && Keys.Values[i + 1].Points.ContainsKey(name);
    }

    internal bool Interpolating(int frame)
    {
        if (Stored(frame) != null) return false;
        int i = LeftIndex(frame);
        return i >= 0 && i+1 < Keys.Count && Keys.Values[i].Curve is Interpolation.Linear or Interpolation.Bezier;
    }

    public bool HoldPreview(int frame)
    {
        if (Samples.ContainsKey(frame) || Samples.ContainsKey(frame+1)) return false;
        int i = LeftIndex(frame);
        return i >= 0 && i+1 < Keys.Count && Keys.Values[i].Curve == Interpolation.Step &&
            Keys.Keys[i+1]-Keys.Keys[i] > 1;
    }

    public void Sample(int frame, Dictionary<string, V> output) => Sample(frame,output,null);

    internal void Sample(int frame, Dictionary<string, V> output, RagdollPose? recovery,float blend = 0)
    {
        if (Samples.Count != 0)
        {
            // A sampled clip may start or finish outside the range of its keys.
            int first = Math.Min(Samples.Keys[0], Keys.Count == 0 ? int.MaxValue : Keys.Keys[0]);
            int at = Math.Clamp(frame,first,LastFrame);
            if (Samples.TryGetValue(at,out var stored))
            {
                foreach (var (name,point) in stored.Points) output[name] = point;
                return;
            }
        }
        if (Keys.Count == 0) return;
        if (!Keys.TryGetValue(frame, out var left) || blend > 0)
        {
            int lo = LeftIndex(frame)+1;
            left = Keys.Values[Math.Max(0, lo - 1)];
            if (lo > 0 && lo < Keys.Count && left.Curve is Interpolation.Linear or Interpolation.Bezier)
            {
                var right = Keys.Values[lo];
                foreach (var (name, authored) in left.Points)
                {
                    // The last baked frame replaces the left endpoint only for simulated tracks.
                    int start = Keys.Keys[lo-1];
                    V p = authored;
                    bool recovering = recovery != null && recovery.Frame >= start &&
                        recovery.Points.ContainsKey(name) && right.Points.ContainsKey(name);
                    if (recovering)
                    {
                        start = recovery!.Frame;
                        p = recovery.Points[name];
                    }
                    float span = Keys.Keys[lo] - start;
                    float amount = (frame - start + blend) / span;
                    V q = right.Points.GetValueOrDefault(name, p);
                    if (left.Curve == Interpolation.Linear) { output[name] = V.Lerp(p, q, amount); continue; }
                    // Cubic Bezier with zero endpoint speed at isolated spans
                    // and shared time-aware tangents between adjacent curves.
                    V a = p, b = q;
                    if (!recovering && lo >= 2 && Keys.Values[lo-2].Curve == Interpolation.Bezier)
                    {
                        int previous = Keys.Keys[lo-2];
                        V before = Keys.Values[lo-2].Points.GetValueOrDefault(name,p);
                        // Keep the tangent continuous on the far side of the recovery key.
                        if (recovery != null && recovery.Frame >= previous && recovery.Frame < start &&
                            recovery.Points.TryGetValue(name,out var baked))
                        {
                            previous = recovery.Frame;
                            before = baked;
                        }
                        a += (q - before) * (span / (3 * (Keys.Keys[lo] - previous)));
                    }
                    if (lo+1 < Keys.Count && right.Curve == Interpolation.Bezier)
                        b -= (Keys.Values[lo+1].Points.GetValueOrDefault(name,q) - p) * (span / (3 * (Keys.Keys[lo+1] - start)));
                    // De Casteljau evaluation avoids large weighted sums near the endpoints.
                    V pa = V.Lerp(p,a,amount), ab = V.Lerp(a,b,amount), bq = V.Lerp(b,q,amount);
                    output[name] = V.Lerp(V.Lerp(pa,ab,amount),V.Lerp(ab,bq,amount),amount);
                }
                if (recovery == null)
                {
                    if (left.RecoveredCurve) PreserveLengths(left,right,output);
                    else
                    {
                        int start = Keys.Keys[lo-1];
                        float t = (frame-start+blend)/(Keys.Keys[lo]-start);
                        if (left.Curve == Interpolation.Bezier) t = t*t*(3-2*t);
                        RotatePose(left,right,t,output);
                    }
                }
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
    internal bool CanChangeType(HashSet<Element> targets) =>
        !Parts.Any(p => p.Anchor != null && (p.Items.Any(targets.Contains) || targets.Any(t => t.Name == p.Anchor)));

    public void Rename(Element e, string name) => RenameMany(new() { [e] = name });

    internal void RenameMany(Dictionary<Element, string> changes, Action? record = null)
    {
        var taken = Items.Where(e => !changes.ContainsKey(e)).Select(e => e.Name).ToHashSet();
        foreach (var name in changes.Values)
        {
            XmlConvert.VerifyNCName(name);
            if (!taken.Add(name)) throw new InvalidDataException($"Name already used in this model: {name}");
        }
        var map = changes.ToDictionary(pair => pair.Key.Name, pair => pair.Value);
        // Move keys simultaneously so A -> AA and AA -> AAA cannot overwrite each other.
        void RemapPoints<T>(Dictionary<string, T> points)
        {
            var moved = points.Where(pair => map.ContainsKey(pair.Key)).ToArray();
            foreach (var pair in moved) points.Remove(pair.Key);
            foreach (var pair in moved) points[map[pair.Key]] = pair.Value;
        }
        record?.Invoke();
        foreach (var p in Parts)
        {
            if (p.Anchor != null && map.TryGetValue(p.Anchor, out var anchor)) p.Anchor = anchor;
            RemapPoints(p.Offsets);
            foreach (var contacts in p.Fulcrums.Values) RemapPoints(contacts);
            foreach (var pose in p.AllPoses) RemapPoints(pose.Points);
        }
        foreach (var x in Items) x.Remap(map);
        foreach (var (element, name) in changes) element.Name = name;
    }
    public Dictionary<string, V> Positions(int frame = -1) => Positions(frame, new());

    internal Dictionary<string, V> Positions(int frame, Dictionary<string, V> d, Dictionary<Part,RagdollPose>? recovery = null)
    {
        d.Clear();
        foreach (var part in Parts)
            foreach (var node in part.Items)
                if (node.Point) d.Add(node.Name, node.Position);
        if (frame >= 0) foreach (var p in Parts) p.Sample(frame, d, recovery?.GetValueOrDefault(p));
        FollowAttachments(d);
        return d;
    }

    // Playback and cloth must use the same attachment positions between keys.
    internal bool BlendPreview(int frame, float blend, Dictionary<string,V> current, Dictionary<string,V> following)
    {
        bool curve = false;
        foreach (var layer in Parts)
        {
            if (layer.LastFrame < 0 || layer.HoldPreview(frame)) continue;
            if (layer.SampleCurvePreview(frame,blend,current)) { curve = true; continue; }
            foreach (var n in layer.Tracks)
                current[n.Name] = V.Lerp(current[n.Name],following[n.Name],blend);
        }
        FollowChildren(current);
        return curve;
    }

    internal void FollowAttachments(Dictionary<string,V> d)
    {
        foreach (var p in Parts) if (p.Anchor != null && d.TryGetValue(p.Anchor, out var anchor))
        {
            foreach (var (key, offset) in p.Offsets) if (d.ContainsKey(key)) d[key] = anchor + offset;
        }
        if (Items.Any(n => n.Type == "MacroNode")) FollowChildren(d);
        else UpdateCenters(d);
    }

    // Resolve across XML layers after sampling, independent of import order.
    // Missing children leave the stored position intact until their layer loads.
    internal void FollowChildren(Dictionary<string, V> positions, HashSet<Element>? moving = null)
    {
        var nodes = Items.Where(n => n.Point).ToDictionary(n => n.Name);
        HashSet<Element> visiting = [], resolved = [];
        // Segment controls are macros at rest, but a weapon clip drives them
        // directly. Their dependent geometry still uses the normal LCC path.
        foreach (var layer in Parts)
            if (layer.LastFrame >= 0)
                foreach (var control in layer.Nodes)
                    if (control.SegmentControl && layer.AllPoses.First().Points.ContainsKey(control.Name))
                        resolved.Add(control);
        V Evaluate(Element node)
        {
            V point = positions[node.Name];
            if (node.Type != "MacroNode" || resolved.Contains(node)) return point;
            if (visiting.Count > 512 || !visiting.Add(node))
                throw new InvalidDataException("Invalid MacroNode chain at " + node.Name);
            int count = (int)node.F("NodesCount");
            bool placing = moving?.Contains(node) == true;
            var children = placing ? new List<V>() : null;
            V weighted = default;
            int i = 1;
            for (; i <= count; i++)
            {
                if (!nodes.TryGetValue(node["ChildNode" + i], out var child) || !node.A.ContainsKey("LCC" + i)) break;
                V position = Evaluate(child);
                weighted += position * node.F("LCC" + i);
                children?.Add(position);
            }
            if (count > 0 && i > count)
            {
                if (placing) node.PlaceMacro(point, children!.ToArray());
                else point = weighted + node.MacroOffset;
            }
            visiting.Remove(node);
            resolved.Add(node);
            return positions[node.Name] = point;
        }
        foreach (var node in nodes.Values)
            if (node.Type == "MacroNode") Evaluate(node);
        UpdateCenters(positions);
    }

    // Count physical nodes once, after resolving attachments and constraints.
    internal static V? WeightedCenter(IEnumerable<Element> nodes, Dictionary<string,V>? pose, out double total)
    {
        total = 0;
        double x = 0, y = 0, z = 0;
        foreach (var node in nodes)
        {
            if (node.Type != "Node") continue;
            double mass = node.F("Mass",1);
            if (mass <= 0) continue;
            var p = pose == null ? node.Position : pose[node.Name];
            total += mass;
            x += p.X * mass;
            y += p.Y * mass;
            z += p.Z * mass;
        }
        return total > 0 ? new V((float)(x/total),(float)(y/total),(float)(z/total)) : null;
    }

    internal void UpdateCenters(Dictionary<string,V>? pose = null)
    {
        var markers = Items.Where(n => n.Type == "CenterOfMass");
        if (!markers.Any()) return;
        var center = WeightedCenter(Items,pose,out double mass);
        foreach (var marker in markers)
        {
            // With zero total mass, retain the movable marker.
            if (pose != null) pose[marker.Name] = center ?? marker.Position;
            else
            {
                if (center is V point && marker.Position != point) marker.Position = point;
                marker.Set("Mass",(float)mass);
            }
        }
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
                if (frame >= 0 && n.IsBlock) n.Rotation = part.RotationAt(frame);
                var before = n.Position;
                var after = d[n.Name];
                if (before.X != after.X) n.Set("X", after.X);
                if (before.Y != after.Y) n.Set("Y", after.Y);
                if (before.Z != after.Z) n.Set("Z", after.Z);
            }
        if (frame < 0) UpdateCenters();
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

    public void Transform(HashSet<Element> chosen, Func<V, V> transform, bool free, Element? pivot = null, bool bindMacros = true)
    {
        var idx = Index();
        var edges = Items.Where(e => e.Type == "Edge" && idx.ContainsKey(e["End1"]) && idx.ContainsKey(e["End2"]))
            .Select(e => (a: idx[e["End1"]], b: idx[e["End2"]], length: e.F("Length"), locked: e.F("Fixed") != 0)).ToList();
        // Fixed pins resist propagation. A directly selected node can be repositioned
        // without toggling the XML flag or unlocking it for the next edit.
        var locked = Items.Where(e => !e.IsBlock && e.F("Fixed") != 0 && !chosen.Contains(e)).ToHashSet();
        foreach (var e in edges.Where(e => e.locked)) { locked.Add(e.a); locked.Add(e.b); }
        foreach (var part in Parts.Where(p => p.Anchor != null)) locked.UnionWith(part.Nodes);
        if (pivot != null && chosen.Contains(pivot)) locked.Add(pivot);
        var moving = chosen.Except(locked).ToHashSet();
        if (moving.Count == 0) return;
        var centers = moving.Where(n => n.Type == "CenterOfMass").ToArray();
        if (centers.Length > 0)
            moving.UnionWith(Items.Where(n => n.Type == "Node" && n.F("Mass",1) > 0 && !locked.Contains(n)));
        var drivers = new Queue<Element>(centers);
        HashSet<Element> visited = [];
        while (drivers.TryDequeue(out var parent))
        {
            if (!visited.Add(parent)) continue;
            foreach (var (key,name) in parent.A)
            {
                if (!key.StartsWith("ChildNode",StringComparison.Ordinal) || !idx.TryGetValue(name,out var child) ||
                    !child.Point || locked.Contains(child)) continue;
                moving.Add(child);
                if (child.Type == "MacroNode") drivers.Enqueue(child);
            }
        }
        var pos = idx.Values.Where(e => e.Point).ToDictionary(e => e, e => e.Position);
        // Carry attached detail (fingers, weapons) with a whole-body transform.
        // A center's child list may only contain the main skeletal nodes.
        bool wholeBody = !free && moving.Count > 1 && centers.Length > 0;
        if (wholeBody)
        {
            bool added;
            do
            {
                added = false;
                foreach (var (a,b,_,_) in edges)
                {
                    if (moving.Contains(a) && !locked.Contains(b) && pos.ContainsKey(b)) added |= moving.Add(b);
                    if (moving.Contains(b) && !locked.Contains(a) && pos.ContainsKey(a)) added |= moving.Add(a);
                }
            } while (added);
        }
        foreach (var p in moving) pos[p] = transform(pos[p]);
        if (!free && (!wholeBody || locked.Count != 0))
        {
            var links = edges.Where(e => pos.ContainsKey(e.a) && pos.ContainsKey(e.b) && e.a != e.b && e.length > 0)
                .Select(e => new Constraints.Link(e.a, e.b, e.length)).ToArray();
            Constraints.Solve(pos, links, moving, locked);
        }
        if (pos.Keys.Any(n => n.Type == "MacroNode"))
        {
            var points = pos.ToDictionary(pair => pair.Key.Name, pair => pair.Value);
            FollowChildren(points, wholeBody || !bindMacros ? null : moving);
            foreach (var node in pos.Keys.Where(n => n.Type == "MacroNode")) pos[node] = points[node.Name];
        }
        foreach (var (e, p) in pos) if (e.Position != p) e.Position = p;
        Apply();
    }
}
[JsonSourceGenerationOptions(IncludeFields = true)]
[JsonSerializable(typeof(SceneData))]
internal partial class SceneJsonContext : JsonSerializerContext;

public class SceneData
{
    public List<Model> Models { get; set; } = [new()];
    public int Frame { get; set; }
    public float Gravity { get; set; } = 980;
    public bool Smooth { get; set; } = true;
    public bool Ground { get; set; } = true;
    public int End { get; set; } = 99;
    public const int DefaultFps = 20;
    public int Fps { get; set; } = DefaultFps;
    public string Save() => JsonSerializer.Serialize(this, SceneJsonContext.Default.SceneData);
    // In-memory history is already in the current format. Loading a file
    // also migrates legacy rigs, which would change an undo snapshot.
    internal static SceneData FromSnapshot(string text) =>
        JsonSerializer.Deserialize(text, SceneJsonContext.Default.SceneData) ?? throw new InvalidDataException();

    public static SceneData Read(string text)
    {
        var s = FromSnapshot(text);
        if (!text.Contains("\"Models\"") || s.Models.Count == 0 || s.End < 0 || s.Fps is < 1 or > 240) throw new InvalidDataException("Invalid GTS scene.");
        foreach (var m in s.Models)
        {
            foreach (var item in m.Items) item.NormalizeAttributes();
            foreach (var layer in m.Parts) layer.CheckRigDefaults();
            // Older scenes stored primitives inside the active XML.
            foreach (var source in m.Parts.ToArray())
                foreach (var block in source.Items.Where(e => e.IsBlock).ToArray())
                {
                    block.A.TryAdd("Fixed","1");
                    block.A.TryAdd("Collisible","1");
                    if (source.Primitive == block && !source.Name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)) continue;
                    source.Items.Remove(block);
                    m.Parts.Add(new Part { Name = block.Name, Items = [block] });
                }
            _ = m.Parts.First(); m.Index(); m.Apply();
        }
        return s;
    }
}
