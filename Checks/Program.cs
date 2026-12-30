using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Gymnast_Tool_Suite;
using Gymnast_Tool_Suite.Core;
using Gymnast_Tool_Suite.Views;
using V = System.Numerics.Vector3;

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
    Console.WriteLine("PASS " + message);
}

foreach (var (input, answer) in new[] { ("500+5", 505), ("500 + 5", 505), ("-(2 + 3)*4/2", -10), ("1e2+2*3", 106) })
    Check(Arithmetic.Integer(input, out int n) && n == answer, input);
foreach (var input in new[] { "1/0", "NaN", "5+", "2 3", "(2", "2e500" })
    Check(!Arithmetic.TryRead(input, out _), "reject " + input);

Part Layer(int size) => new() { Items = Enumerable.Range(0, size).Select(i => Element.Create($"N{i}", "Node")).ToList() };
var path = Path.GetTempFileName();
try
{
    void Clip(int width, bool broken = false)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(2);
        for (int f = 0; f < 2; f++)
        {
            writer.Write((byte)f);
            writer.Write(broken && f == 1 ? width - 1 : width);
            for (int i = 0; i < width; i++) { writer.Write((float)i); writer.Write((float)f); writer.Write(0f); }
        }
    }
    var first = Layer(46);
    var second = Layer(40);
    Clip(100);
    Formats.Import(first, path, second);
    Check(first.Keys[1].Points.Count == 46 && second.Keys[1].Points.Count == 40 &&
        second.Keys[1].Points["N39"] == new V(85,1,0) && second.Keys[1].Flag == 1, "100 to 46 + 40, skipping 14 each frame");
    Formats.Import(first, path);
    Check(first.Keys[1].Points["N45"] == new V(45,1,0), "cap to one layer");
    foreach (var width in new[] { 45, 85, 100 })
    {
        Clip(width, width == 100);
        var before = first.Keys;
        try { Formats.Import(first, path, width == 45 ? null : second); throw new Exception("accepted invalid clip"); }
        catch (InvalidDataException) { Check(first.Keys == before, $"atomic rejection, width {width}"); }
    }
    if (args.Length > 0)
    {
        var body = Formats.Load(Path.Combine(args[0], "models/0.xml"));
        var bike = Formats.Load(Path.Combine(args[0], "models/bike.xml"));
        var names = new ImportNames(new Model(), body);
        while (names.Index < names.Conflicts.Count) names.Choose(names.Suggest());
        names.Apply();
        var rig = new Model { Parts = [body] };
        var toe = rig.Index()["NToeTip_1"];
        var rest = rig.Positions();
        rig.Transform([toe], v => v + V.UnitX * 50, true);
        Check(toe.Position == rest[toe.Name] + V.UnitX * 50 &&
            body.Nodes.Except([toe]).All(n => n.Position == rest[n.Name]), "Vector toe moves independently");
        Formats.Import(body, Path.Combine(args[0], "animations/data/bike_accelerate.bin"), bike);
        Check(body.Keys.Count == 33 && bike.Keys.Count == 33 && bike.Keys[32].Points.Count == 28, "Vector bike animation");
        Formats.Xml([body], path);
        Check(!File.ReadAllText(path).Contains("Passive=") && !File.ReadAllText(path).Contains("PinFixed="), "XML cleanup");
    }
}
finally { File.Delete(path); }

Environment.SetEnvironmentVariable("GTS_RENDERER", "cpu");
AppBuilder.Configure<App>().UseHeadless(new()).SetupWithoutStarting();
var ui = new MainView();
var w = new Window { Content = ui, Width = 1200, Height = 800 };
w.Show();
void Pump()
{
    Dispatcher.UIThread.RunJobs();
    AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
    Dispatcher.UIThread.RunJobs();
}
var a = Element.Create("A", "Node", new(-40,0,0));
var b = Element.Create("B", "Node", new(40,0,0));
var c = Element.Create("C", "Node", new(0,50,0));
var edge = new Element { Name = "AB", ["Type"] = "Edge", ["End1"] = "A", ["End2"] = "B", ["Length"] = "80" };
ui.part.Items.AddRange([a,b,c,edge]);
ui.Activate(ui.model, ui.part, c);
Pump();
ui.Fit(); Pump();
var view = ui.GetVisualDescendants().OfType<Viewport>().First();
Point Screen(V point) => view.TranslatePoint(view.P(point), w)!.Value;
void Drag(Point from, Point to, MouseButton button = MouseButton.Left)
{
    w.MouseMove(from);
    w.MouseDown(from,button);
    w.MouseMove(to, button == MouseButton.Left ? RawInputModifiers.LeftMouseButton : RawInputModifiers.MiddleMouseButton);
    w.MouseUp(to,button);
    Pump();
}
void Click(V point) => Drag(Screen(point), Screen(point));
var coordinate = ui.GetVisualDescendants().OfType<TextBox>().First(box => box.Text == "50");
coordinate.Focus();
coordinate.Text = "500 + 5";
view.Focus(); Pump();
Check(c.Position.Y == 505, "arithmetic in a live coordinate field");
c.Position = new(0,50,0);
ui.Refresh(); Pump();
var combo = ui.GetVisualDescendants().OfType<ComboBox>().First(box => box.SelectedItem as string == "Node");
combo.SelectedIndex = 1; Pump();
Check(c.Type == "MacroNode" && c.Position == new V(0,50,0), "type switch preserves placement");
var setup = ui.GetVisualDescendants().OfType<Button>().First(btn => btn.Content?.ToString() == "Set up child nodes…");
setup.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent)); Pump();
Click(a.Position);
w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None); Pump();
Check(c["ChildNode1"] == "A" && c.Position == new V(0,50,0), "child picker and Enter");
Drag(Screen(c.Position), Screen(c.Position) + new Point(32,0));
Check(c.Position != new V(0,50,0) && a.Position == new V(-40,0,0), "direct macro drag");
for (int i = 0; i < 2; i++)
{
    ui.Run("Capsule tool"); Pump();
    Click(V.Zero);
}
Check(ui.part.Items.Count(e => e.Type == "Capsule") == 2, "two capsules on one edge");
var cap = ui.selected.Single();
ui.Run("Scale"); Pump();
Drag(Screen(V.Zero), Screen(V.Zero) + new Point(36,0), MouseButton.Middle);
Check(cap.F("Radius1") > 4 && cap.F("Radius2") == cap.F("Radius1") && a.Position.X == -40, "radius scaling");
Drag(Screen(a.Position), Screen(V.Lerp(a.Position,b.Position,.25f)));
Check(Math.Abs(cap.F("Margin1") - .25f) < .005 && cap.F("Margin2") == 0, "margin drag");
ui.Run("Triangle tool"); Pump();
Click(a.Position); Click(b.Position); Click(c.Position);
Check(ui.tool == "Select" && ui.part.Items.Count(e => e.Type == "Triangle") == 1, "one-shot triangle");

void Press(Control root, string label)
{
    var button = root.GetVisualDescendants().OfType<Button>().Single(b => b.Content?.ToString() == label);
    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
    Pump();
}

var d = Element.Create("D", "Node", new(-30,35,0));
var e = Element.Create("E", "Node", new(30,35,0));
ui.part.Items.AddRange([d,e]);
ui.Activate(ui.model, ui.part, c);
ui.Refresh(); Pump();
Press(ui, "Set up child nodes…");
Click(b.Position);
w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None); Pump();
Check(!ui.PickingPivot && c["ChildNode1"] == "A", "cancel leaves children intact");
Press(ui, "Set up child nodes…");
Click(new V(10,15,0));
Check(!ui.PickingPivot && c["ChildNode1"] == "A", "empty click cancels an empty picker");
Press(ui, "Set up child nodes…");
Click(b.Position); Click(new V(10,15,0));
Check(!ui.PickingPivot && c["ChildNode1"] == "B", "empty click accepts a child");
Press(ui, "Set up child nodes…");
Click(a.Position); Click(b.Position); Click(d.Position); Click(e.Position);
Check(!ui.PickingPivot && c.F("NodesCount") == 4 && c["ChildNode4"] == "E", "automatic completion at four children");
b["Rank"] = "1";
foreach (var tool in new[] { "Move", "Rotate", "Scale", "Select" })
{
    ui.Run(tool); ui.Activate(ui.model, ui.part); Pump();
    Click(d.Position);
    Click(a.Position); Click(a.Position);
    Check(ui.selected.SetEquals([a,b]), "double click in " + tool);
}

ui.Activate(ui.model, ui.part, edge);
ui.Run("Scale"); Pump();
Drag(Screen(V.Zero), Screen(V.Zero) + new Point(15,0), MouseButton.Middle);
Check(V.Distance(a.Position, b.Position) > 80 && a.Position.Y == b.Position.Y, "edge length scales without Ctrl");
var target = Layer(1);
target.Name = "prop.xml";
target.Nodes.Single().Position = new(15,30,0);
ui.model.Parts.Add(target);
ui.Refresh(); Pump();
path = Path.GetTempFileName();
try
{
    using (var writer = new BinaryWriter(File.Create(path)))
    {
        writer.Write(1); writer.Write((byte)0); writer.Write(6);
        for (int i = 0; i < 6; i++) { writer.Write((float)i); writer.Write(0f); writer.Write(0f); }
    }
    var load = ui.ImportAnimation(path);
    Pump();
    Press(w.OwnedWindows.Single(), "Import To Model");
    w.MouseMove(Screen(target.Nodes.Single().Position)); Pump();
    Check(ui.HoverSource == target, "source picker hover");
    Click(target.Nodes.Single().Position);
    Check(load.IsCompletedSuccessfully && ui.part.Keys[0].Points.Count == 5 &&
        target.Keys[0].Points["N0"].X == 5, "combined import from the viewport");
    ui.Run("Undo"); Pump();
    Check(ui.model.Parts.All(p => p.Keys.Count == 0), "one undo restores both XML layers");
}
finally { File.Delete(path); }
