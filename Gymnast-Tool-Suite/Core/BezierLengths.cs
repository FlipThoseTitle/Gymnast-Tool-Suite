namespace Gymnast_Tool_Suite.Core;

public partial class Part
{
    // Independent XYZ curves can cut across a rotation and collapse the limb.
    // Project only rigid edges that agree with both authored poses. Leave
    // intentionally stretched edges and pinned nodes under animator control.
    private void PreserveLengths(Pose left, Pose right, Dictionary<string,V> pose)
    {
        Dictionary<string,int> index = [];
        List<(string Name,bool Fixed)> nodes = [];
        foreach (var node in Items)
            if (node.Type == "Node" && left.Points.ContainsKey(node.Name) && right.Points.ContainsKey(node.Name))
            {
                index[node.Name] = nodes.Count;
                nodes.Add((node.Name,node.F("Fixed") != 0));
            }
        if (nodes.Count < 2) return;
        List<(int A,int B,float Length,V Direction)> links = [];
        foreach (var edge in Items)
        {
            if (edge.Type != "Edge") continue;
            string a = edge["End1"], b = edge["End2"];
            if (!index.TryGetValue(a,out int i) || !index.TryGetValue(b,out int j) ||
                i == j || nodes[i].Fixed && nodes[j].Fixed) continue;
            float length = edge.F("Length");
            var before = left.Points[b]-left.Points[a];
            var after = right.Points[b]-right.Points[a];
            float tolerance = Math.Max(.05f,length*.015f);
            if (length <= .001f || Math.Abs(before.Length()-length)>tolerance ||
                Math.Abs(after.Length()-length)>tolerance) continue;
            V direction = before.LengthSquared()>1e-8f ? V.Normalize(before) : V.UnitX;
            links.Add((i,j,length,direction));
        }
        if (links.Count == 0) return;
        var points = new V[nodes.Count];
        for (int i=0;i<nodes.Count;i++) points[i] = pose[nodes[i].Name];
        for (int pass=0;pass<48;pass++)
        {
            float worst = 0;
            for (int k=0;k<links.Count;k++)
            {
                var (a,b,length,fallback) = links[pass%2==0 ? k : links.Count-1-k];
                V delta = points[b]-points[a];
                float distance = delta.Length(), error = distance-length;
                worst = Math.Max(worst,Math.Abs(error));
                var correction = (distance > 1e-6f ? delta/distance : fallback)*error;
                if (!nodes[a].Fixed) points[a] += correction*(nodes[b].Fixed ? 1 : .5f);
                if (!nodes[b].Fixed) points[b] -= correction*(nodes[a].Fixed ? 1 : .5f);
            }
            if (worst < .001f) break;
        }
        for (int i=0;i<nodes.Count;i++) pose[nodes[i].Name] = points[i];
    }
}
