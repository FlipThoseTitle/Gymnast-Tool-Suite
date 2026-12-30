using System.Reflection;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly Dictionary<string, Button> buttons = [];
    readonly Dictionary<string, MenuItem> checks = [];
    static readonly string[] modes = ["Select", "Move", "Rotate", "Scale", "Node", "Edge", "Muscle", "Capsule tool", "Triangle tool", "Cube"];
    static readonly string[] skins = ["Onion off", "Previous frames", "Previous and next", "Continuous"];
    static readonly string[] layouts = ["1 Window", "2 Windows", "4 Windows"];
    static readonly string[] filters = ["Free selection", "Nodes only", "Edges only", "Figures only"];
    internal string filter = filters[0];
    internal bool Allows(Element e) => filter == filters[0] || filter == e.Section + " only";
    static readonly string[] toggles = ["Nodes", "Edges", "Muscles", "Triangle", "Capsule", "-", "Center of Mass", "Trajectory Path", "Onion Skin", "Grid Floor", "Origin Axis", "-", "Silhouette Mode", "Shadow"];
    void BuildMenu()
    {
        MenuItem Menu(string title, params object[] items)
        {
            var m = new MenuItem { Header = title };
            foreach (var o in items)
            {
                if (o is not string n) { m.Items.Add(o); continue; }
                if (n == "-") { m.Items.Add(new Separator()); continue; }
                var child = new MenuItem { Header = n };
                if (title is "Display" or "Window" or "Mode") { child.ToggleType = MenuItemToggleType.CheckBox; checks[n] = child; }
                child.Click += (_, _) => Run(n); m.Items.Add(child);
            }
            return m;
        }
        Menus.Items.Add(Menu("File", "New Scene", "Open…", "-", "Save", "Save as…", "-", Menu("Import", "Model…", "Merge into model…", "Animation…"), Menu("Export", Menu("Model", "XML", "Active XML only", "OBJ", "FBX"), Menu("Animation", "Bin", "Bytes")), "-", "Quit"));
        Menus.Items.Add(Menu("Edit", "Undo", "Redo", "-", "Cut", "Copy", "Paste", "Delete", "Duplicate", "Select All", "-", "Create MacroNode", "Create CenterOfMass", "Preferences…"));
        Menus.Items.Add(Menu("Window", layouts)); Menus.Items.Add(Menu("Display", toggles)); Menus.Items.Add(Menu("Mode", filters));
        var version = typeof(MainView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        Menus.Items.Add(Menu("About", "GitHub", "Credits", "Check for Updates…", "-", new MenuItem { Header = $"Gymnast Tool Suite   {version}", IsEnabled = false }));
    }
    static Border Divider() => new() { Width = 1, Height = 22, Background = Brush.Parse("#888888"), Margin = new(3, 0) };
    void Toolbar()
    {
        string[] names = [.. modes.Take(4), "-", .. modes.Skip(4), "-", "Center of Mass", "Trajectory Path", "Grid Floor", "Silhouette Mode", "Shadow", "-", .. layouts, "-", .. skins, .. filters];
        string[] icons = [
        "M3 2L8 20 11 13 18 10Z","M11 1V21M1 11H21M7 5L11 1 15 5M7 17L11 21 15 17M5 7L1 11 5 15M17 7L21 11 17 15",
        "M18 7A8 8 0 1 0 19 14M12 7H18V1","M3 12V19H10V12Z M11 11L20 2H13M20 2V9",
        "M5 11A6 6 0 1 0 17 11A6 6 0 1 0 5 11Z",
        "M6 16L16 6","M6 16L16 6","M6 16L16 6",
        "M3 13L15 3 19 19Z","M2 6L11 1 20 6V16L11 21 2 16Z M2 6L11 11 20 6M11 11V21",
        "M4 4H18V18H4Z M11 6V16M6 11H16","M2 18Q8 -7 20 14","M1 18L6 4H16L21 18Z M11 4V18M4 11H18",
        "M10 3A2 2 0 1 1 14 3A2 2 0 1 1 10 3M10 6L14 6 17 10 20 10 20 12 16 12 14 10 13 14 17 18 16 21 11 16 7 18 6 22 3 22 5 16 9 13 10 9 7 11 4 9 5 7 7 8Z",
        "M6 11A5 5 0 1 1 16 11A5 5 0 1 1 6 11 M11 0V4M11 18V22M0 11H4M18 11H22M3 3L6 6M16 16L19 19M3 19L6 16M16 6L19 3",
        "M1 3H21V19H1Z","M1 3H21V19H1Z M11 3V19","M1 2H21V20H1Z M11 2V20M1 11H21","","","","","M3 2L8 20 11 13 18 10Z","M5 11A6 6 0 1 0 17 11A6 6 0 1 0 5 11Z","M6 16L16 6","M3 13L15 3 19 19Z"];
        int i = 0;
        foreach (var n in names)
        {
            if (n == "-") { Tools.Children.Add(Divider()); continue; }
            Canvas icon = new() { Width = 22, Height = 22 };
            var ink = Brush.Parse("#111111");
            if (i == 7) icon.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M6 16L16 6"), Stroke = Brushes.Gray, StrokeThickness = 11, StrokeLineCap = PenLineCap.Round });
            if (icons[i] != "") icon.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(icons[i]), Stroke = i == 6 ? Brushes.Crimson : ink, StrokeThickness = i == 6 ? 2.5 : i is 13 or 8 or 25 ? .5 : 1.6, Fill = i is 0 or 13 or 22 ? ink : i is 8 or 25 ? Brushes.Gray : null });
            void Dot(double x, double y, double opacity = 1, bool solid = false)
            {
                var dot = new Ellipse { Width = 6, Height = 6, Stroke = ink, StrokeThickness = 1.5, Fill = solid ? ink : Brushes.White, Opacity = opacity };
                Canvas.SetLeft(dot, x - 3); Canvas.SetTop(dot, y - 3); icon.Children.Add(dot);
            }
            if (i is 5 or 6 or 24) { Dot(4, 18); Dot(18, 4); }
            if (i == 7) { Dot(6, 16); Dot(16, 6); }
            if (i is 8 or 25) { Dot(3, 13); Dot(15, 3); Dot(19, 19); }
            if (i == 10) { Dot(4, 4); Dot(18, 4); Dot(4, 18); Dot(18, 18); }
            if (i == 11) { Dot(2, 18); Dot(10, 5); Dot(20, 14); }
            if (i is >= 18 and < 22) { int count = i - 17; for (int j = 0; j < count; j++) Dot(11 + (j - (count - 1) * .5) * 5, 11, i == 20 && j != 1 ? .3 : i == 20 ? 1 : (j + 1d) / count, true); }
            var b = Btn("", () => Run(n)); b.Content = new Viewbox { Width = 17, Height = 17, Child = icon }; b.Padding = new(3); if (i >= 22) b.Padding = new(5, 0);
            ToolTip.SetTip(b, n.Replace(" tool", "")); buttons[n] = b; (i >= 22 ? ModeTools : Tools).Children.Add(b); i++;
        }
    }
}
