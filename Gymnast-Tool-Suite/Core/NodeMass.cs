namespace Gymnast_Tool_Suite.Core;

// Capture the selection when the editor opens. A focus change can select
// another object before the text box commits its edit.
internal sealed class NodeMass(IEnumerable<Element> selection)
{
    readonly Element[] nodes = selection.Where(e => e.Point && !e.IsBlock && e.Type != "CenterOfMass").Distinct().ToArray();
    public int Count => nodes.Length;
    public double Total => nodes.Sum(e => double.TryParse(e["Mass"], NumberStyles.Float,
        CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : 0);
    public string Display => Total.ToString("G7", CultureInfo.InvariantCulture);

    public void Distribute(string text)
    {
        if (Count == 0 || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double total)
            || !double.IsFinite(total) || total < 0)
            throw new InvalidDataException("Enter a non-negative mass in kilograms.");
        double share = total / Count;
        if (!float.IsFinite((float)share) || total > 0 && (float)share == 0)
            throw new InvalidDataException("The mass per node is outside the supported range.");
        string value = share.ToString("R", CultureInfo.InvariantCulture);
        foreach (var node in nodes) node["Mass"] = value;
    }
}

