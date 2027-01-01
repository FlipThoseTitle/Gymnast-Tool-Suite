using System.Numerics;
using System.Threading;

namespace Gymnast_Tool_Suite.Core;

internal static class FulcrumContacts
{
    const int Ground = -1, World = -2;
    // Authored toe and hand markers can sit just above the visible sole or palm.
    // These are detection tolerances in cm. A hit always lies on the actual face.
    const float MarkerGap = 2.5f, PointGap = .35f;

    readonly record struct Surface(V Center, Quaternion Rotation, V Half, float Rise)
    {
        public V Local(V point) => V.Transform(point-Center,Quaternion.Conjugate(Rotation));
        public V Global(V point) => Center+V.Transform(point,Rotation);

        // Both shapes are extrusions of a four-sided profile. Check the caps
        // and the bounded edges so a sloping face never extends past a corner.
        public V Nearest(V p)
        {
            float x = Half.X, y = Half.Y, z = Half.Z;
            Span<V> corners = stackalloc V[4] { new(-x,-y,0),new(x,-y,0),new(x,y,0),new(-x,y-Rise,0) };
            V xy = new(p.X,p.Y,0);
            bool inside = Math.Abs(p.X)<=x && p.Y>=-y && p.Y<=y-Rise*(x-p.X)/(2*x);
            V best = new(p.X,p.Y,MathF.CopySign(z,p.Z));
            float distance = inside ? V.DistanceSquared(p,best) : float.PositiveInfinity;
            for (int i=0;i<4;i++)
            {
                V a = corners[i], d = corners[(i+1)%4]-a;
                float t = Math.Clamp(V.Dot(xy-a,d)/Math.Max(1e-12f,d.LengthSquared()),0,1);
                V hit = (a+t*d) with { Z = Math.Clamp(p.Z,-z,z) };
                float next = V.DistanceSquared(p,hit);
                if (next < distance) { best = hit; distance = next; }
            }
            return best;
        }
    }

    readonly record struct Contact(int Surface, V Local, V Anchor, V Position, bool Manual, bool Held);

    internal static Dictionary<string,V>[] Detect(SceneData scene, Model model, Part part, int start,
        Dictionary<string,V>[] input, bool automatic, CancellationToken token, bool[]? touching = null)
    {
        var result = new Dictionary<string,V>[input.Length];
        var blocks = (from owner in scene.Models from source in owner.Parts
                      from block in source.Items where block.IsBlock && Floor.Enabled(block)
                      select (owner,source,block)).ToArray();
        var surfaces = new Surface[blocks.Length];
        Dictionary<string,V> sample = [];
        var nodes = part.Nodes.Where(n=>n.F("Fixed")==0).Select(n => (n.Name, Enabled: Floor.Enabled(n) && n.Type == "Node" &&
            n.Name is not ("Camera" or "DetectorH" or "DetectorV"),
            Gap: IsMarker(n.Name) ? MarkerGap : PointGap)).ToArray();
        Contact?[] previous = new Contact?[nodes.Length];
        for (int i=0;i<input.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            int frame = start+i;
            var marks = part.Fulcrums.GetValueOrDefault(frame);
            result[i] = [];
            for (int b=0;b<blocks.Length;b++)
            {
                var (owner,source,block) = blocks[b];
                if (owner != model || !input[i].TryGetValue(block.Name,out V center))
                {
                    sample.Clear();
                    source.Sample(frame,sample);
                    center = sample.GetValueOrDefault(block.Name,block.Position);
                }
                surfaces[b] = new(center,source.RotationAt(frame),Blocks.Size(block)*.5f,Blocks.Rise(block));
            }
            for (int j=0;j<nodes.Length;j++)
            {
                var (name,enabled,gap) = nodes[j];
                var last = previous[j];
                previous[j] = null;
                bool? mark = marks != null && marks.TryGetValue(name,out var value) ? value : null;
                bool manual = mark == true;
                if (mark == false || !manual && (!automatic || !enabled) ||
                    !input[i].TryGetValue(name,out var point)) continue;

                if (manual && last is { Manual:true } held)
                {
                    // Keep the original local coordinates even if the authored
                    // limb moves away from a manually selected support.
                    result[i][name] = held.Surface < 0 ? held.Anchor : surfaces[held.Surface].Global(held.Anchor);
                    previous[j] = held;
                    continue;
                }
                float limit = manual ? MarkerGap : gap;
                int surface = World;
                V local = point, anchor = point;
                float best = limit*limit;
                if (scene.Ground && point.Y*point.Y <= best)
                {
                    surface = Ground;
                    anchor.Y = 0;
                    best = point.Y*point.Y;
                }
                for (int b=0;b<surfaces.Length;b++)
                {
                    var box = surfaces[b];
                    V p = box.Local(point);
                    if (box.Half.X<=0 || V.Max(V.Abs(p)-box.Half,V.Zero).LengthSquared()>best) continue;
                    V hit = box.Nearest(p);
                    float distance = V.DistanceSquared(p,hit);
                    if (distance > best) continue;
                    best = distance;
                    surface = b;
                    local = p;
                    anchor = hit;
                }
                if (!manual && surface == World) continue;
                if (touching != null && !manual) touching[i] = true;
                bool pin = manual;
                // A single brush or impact is not a plant. Confirm a quiet
                // pair in the surface's frame, then include its first sample.
                if (!manual && last is { Manual:false } prior && prior.Surface == surface &&
                    V.Distance(local,prior.Local)*scene.Fps <= (prior.Held ? 40 : 25) &&
                    V.Distance(anchor,prior.Anchor) <= 3)
                {
                    pin = true;
                    anchor = prior.Anchor;
                    if (!prior.Held) result[i-1][name] = prior.Position;
                }
                V position = surface < 0 ? anchor : surfaces[surface].Global(anchor);
                previous[j] = new Contact(surface,local,anchor,position,manual,pin);
                if (pin) result[i][name] = position;
            }
        }
        if (automatic) Prune(part,start,result,token);
        return result;
    }

    // Projecting the toe and heel separately can shorten their rigid link.
    // Keep the longest established plant and let the other end roll freely.
    // Explicit holds always win, including conflicts the editor must report.
    static void Prune(Part part,int start,Dictionary<string,V>[] pins,CancellationToken token)
    {
        Dictionary<string,List<(string Other,float Length)>> links = [];
        void Link(string a,string b,float length)
        {
            if (!links.TryGetValue(a,out var neighbors)) links[a] = neighbors = [];
            neighbors.Add((b,length));
        }
        foreach (var edge in part.Items.Where(e => e.Type == "Edge" && e.F("Length")>0))
        {
            Link(edge["End1"],edge["End2"],edge.F("Length"));
            Link(edge["End2"],edge["End1"],edge.F("Length"));
        }
        if (links.Count == 0) return;
        Dictionary<string,(int First,int Last)> runs = [];
        HashSet<string> kept = [];
        for (int i=0;i<pins.Length;i++)
        {
            token.ThrowIfCancellationRequested();
            var frame = pins[i];
            foreach (var name in frame.Keys)
            {
                if (runs.TryGetValue(name,out var run) && run.Last >= i) continue;
                int end = i;
                while (end+1<pins.Length && pins[end+1].ContainsKey(name)) end++;
                runs[name] = (i,end);
            }
            if (frame.Count < 2) continue;
            var manual = part.Fulcrums.GetValueOrDefault(start+i);
            bool Explicit(string name) => manual?.GetValueOrDefault(name) == true;
            kept.Clear();
            foreach (var name in frame.Keys.OrderByDescending(Explicit)
                .ThenByDescending(n => runs[n].Last-runs[n].First)
                .ThenBy(n => runs[n].First).ThenBy(n => n,StringComparer.Ordinal).ToArray())
            {
                if (!Explicit(name) && links.TryGetValue(name,out var neighbors) &&
                    neighbors.Any(e => kept.Contains(e.Other) &&
                        Math.Abs(V.Distance(frame[name],frame[e.Other])-e.Length)>.1f))
                    frame.Remove(name);
                else kept.Add(name);
            }
        }
    }

    static bool IsMarker(string name) =>
        new[] { "Toe","Heel","Foot","Hand","Knuckle","Finger","Wrist","Palm" }
            .Any(label => name.Contains(label,StringComparison.OrdinalIgnoreCase));
}
