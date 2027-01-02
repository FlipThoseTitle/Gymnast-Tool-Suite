using System.Reflection;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    readonly Dictionary<string, Button> buttons = [];
    readonly Dictionary<string, MenuItem> checks = [];
    static readonly string[] modes = ["Select", "Move", "Rotate", "Scale", "Node", "Edge", "Muscle", "Capsule tool", "Triangle tool", "Cube", "Trapezoid"];
    internal static readonly string[] displayTools = ["Center of Mass", "Trajectory Path", "Angular Momentum", "Grid", "Origin Axis", "Silhouette Mode", "Shadow"];
    static readonly string[] skins = ["Onion off", "Previous frames", "Previous and next", "Continuous"];
    static readonly string[] layouts = ["1 Window", "2 Windows", "4 Windows"];
    static readonly string[] filters = ["Free Selection", "Nodes Only", "Edges Only", "Figures Only"];
    internal string filter = filters[0];
    internal bool Allows(Element e)
    {
        if (!ModellingMode) return filter == filters[0] || filter == e.Section + " Only" || e.IsBlock && filter == "Figures Only";
        if (e.F("Visible",1) == 0 || !e.IsBlock && !show.Contains(e.Type switch
            {
                "Node" or "MacroNode" => "Nodes", "CenterOfMass" => "Center of Mass",
                "Edge" => "Edges", "Muscle" => "Muscles", _ => e.Type
            })) return false;
        return filter switch
        {
            "Nodes Only" => e.Type == "Node",
            "Edges Only" => e.Type == "Edge",
            "Figures Only" => e.Type == "Triangle",
            _ => true
        };
    }
    static readonly string[] toggles = ["Nodes", "Edges", "Muscles", "Triangle", "Capsule", "-", "Center of Mass", "Trajectory Path", "Trajectory Edit", "Angular Momentum", "Onion Skin", "Grid", "Origin Axis", "-", "Silhouette Mode", "Shadow", "-", "Show Control"];
    static Control? MenuIcon(string name)
    {
        string? path = name switch
        {
            "New Scene" => "M3 1H10L14 5V15H3Z M10 1V5H14M6 10H11M8.5 7.5V12.5",
            "Open…" => "M1 13V3H6L8 5H13V7M1 13L4 7H15L12 13Z",
            "Save" => "M2 2H12L14 4V14H2Z M5 2V6H11V2M5 14V9H11V14",
            "Save As…" => "M7 14H2V2H12L14 4M5 2V6H10V2M8 15L9 12L14 7L16 9L11 14Z",
            "Import" => "M8 1V11M4 7L8 11L12 7M2 10V14H14V10",
            "Export" => "M8 11V1M4 5L8 1L12 5M2 10V14H14V10",
            "Model" or "Model…" or "OBJ" or "FBX" => "M1 4L8 1L15 4V12L8 15L1 12Z M1 4L8 7L15 4M8 7V15",
            "Add into Model…" => "M2 2H12V7M2 2V12H7M7 7H15V15H7Z M11 9V13M9 11H13",
            "Animation" or "Animation…" or "Bin" or "Bytes" => "M1 2H15V14H1Z M6 5L11 8L6 11Z",
            "XML" or "Active XML Only" => "M5 4L1 8L5 12M11 4L15 8L11 12M10 2L6 14",
            "Quit" => "M7 2H2V14H7M6 8H15M11 4L15 8L11 12",
            "Undo" => "M1 6H10Q15 6 14 13M5 2L1 6L5 10",
            "Redo" => "M15 6H6Q1 6 2 13M11 2L15 6L11 10",
            "Cut" => "M6 11L14 1M10 11L2 1M6 12A2.4 2.4 0 1 0 6 13Z M10 12A2.4 2.4 0 1 1 10 13Z",
            "Copy" => "M4 11H1V1H10V4M5 5H14V15H5Z M7 8H12M7 11H12",
            "Paste" => "M5 3H2V15H14V3H11M5 1H11V5H5Z M5 8H11M5 11H10",
            "Delete" => "M1 4H15M6 4V1H10V4M3 4L4 15H12L13 4M6 6V12M10 6V12",
            "Duplicate" => "M4 11H1V1H10V4M5 5H15V15H5Z M10 7V13M7 10H13",
            "Select All" => "M1 5V1H5M11 1H15V5M1 11V15H5M11 15H15V11M5 5H11V11H5Z",
            "Create MacroNode" or "Figures Only" => "M8 1L1 14H15Z M8 1V9L1 14M8 9L15 14",
            "Create Center of Mass" => "M3 8A5 5 0 1 0 13 8A5 5 0 1 0 3 8M8 0V16M0 8H16",
            "Generate Automatic Muscles…" => "M1 13L7 5 14 13M1 13H14M10 3H16M13 0V6",
            "Create" => "M8 1V15M1 8H15",
            "Create Cube" => "M1 4L8 1 15 4V12L8 15 1 12Z M1 4L8 7 15 4M8 7V15",
            "Create Trapezoid" => "M1 9L11 4V14H1Z M1 9L5 6 15 1V11L11 14M11 4L15 1",
            "Create Tetrahedron" => "M1 14L8 2L15 14ZM1 14L8 10L15 14M8 10V2",
            "Create Triangle" => "M1 14L8 2 15 14Z",
            "Create Capsule" => "M2 10L10 2A3 3 0 0 1 14 6L6 14A3 3 0 0 1 2 10Z",
            "Create Muscle" or "Connect All Muscles" or "Generate Skeleton Muscles" => "M2 2H14V14H2Z M2 2L14 14M2 14L14 2",
            "Toggle Visibility" => "M1 8Q8 -2 15 8Q8 18 1 8Z M6 8A2 2 0 1 0 10 8A2 2 0 1 0 6 8",
            "Preferences…" => "M1 4H4M7 4H15M4 2H7V6H4Z M1 12H9M12 12H15M9 10H12V14H9Z",
            "1 Window" => "M1 2H15V14H1Z",
            "2 Windows" => "M1 2H15V14H1Z M8 2V14",
            "4 Windows" => "M1 2H15V14H1Z M8 2V14M1 8H15",
            "Free Selection" => "M2 1L6 14L9 9L14 7Z",
            "Create Node" or "Nodes Only" => "M3 8A5 5 0 1 0 13 8A5 5 0 1 0 3 8",
            "Create Edges" or "Connect All Edges" or "Edges Only" => "M5 11L11 5M5 12A2 2 0 1 0 5 13Z M11 3A2 2 0 1 1 11 4Z",
            "Keybinds" => "M1 3H15V13H1Z M3 6H5M7 6H9M11 6H13M3 8H5M7 8H9M11 8H13M5 11H11",
            "GitHub" => "M4 4V12M12 4V6Q12 9 4 9M6 3A2 2 0 1 0 6 4ZM10 3A2 2 0 1 1 10 4ZM6 12A2 2 0 1 0 6 13Z",
            "Credits" => "M5 5A3 3 0 1 0 11 5A3 3 0 1 0 5 5M2 15Q2 9 8 9Q14 9 14 15Z",
            "Check for Updates…" => "M14 6A6 6 0 1 0 14 10M14 1V6H9",
            _ => null
        };
        if (path == null) return null;
        var canvas = new Canvas { Width = 16, Height = 16 };
        canvas.Children.Add(new Avalonia.Controls.Shapes.Path
        {
            Data = Geometry.Parse(path), StrokeThickness = 1.35,
            Stroke = name is "Quit" or "Delete" ? Brushes.Firebrick : Brush.Parse("#213959")
        });
        return canvas;
    }

    void BuildMenu()
    {
        MenuItem Menu(string title, params object[] items)
        {
            var m = new MenuItem { Header = title, Icon = MenuIcon(title) };
            foreach (var o in items)
            {
                if (o is not string n) { m.Items.Add(o); continue; }
                if (n == "-") { m.Items.Add(new Separator()); continue; }
                var child = new MenuItem { Header = n };
                if (title == "Edit" && n.EndsWith(" Pose",StringComparison.Ordinal))
                {
                    if (n == "Copy Pose" && m.Items.Last() is Separator separator) motionControls.Add(separator);
                    motionControls.Add(child);
                }
                if (title is "Create" or "Mode" or "Window" or "Display")
                    Hints.Tool(child,n);
                if (title != "Display") child.Icon = MenuIcon(n);
                if (title is "Display" or "Window" or "Mode") { child.ToggleType = MenuItemToggleType.CheckBox; checks[n] = child; }
                child.Click += (_, _) => Run(n); m.Items.Add(child);
            }
            return m;
        }
        Menus.Items.Add(Menu("File", "New Scene", "Open…", "-", "Save", "Save As…", "-", Menu("Import", "Model…", "Add into Model…", "Animation…"), Menu("Export", Menu("Model", "XML", "Active XML Only", "OBJ", "FBX"), Menu("Animation", "Bin", "Bytes")), "-", "Quit"));
        Menus.Items.Add(Menu("Edit", "Undo", "Redo", "-", "Cut", "Copy", "Paste", "Delete", "Duplicate", "Select All", "Toggle Visibility", "-", "Copy Pose", "Paste Pose", "Mirror Pose", "Paste Mirrored Pose", "-", "Preferences…"));
        Menus.Items.Add(Menu("Create", "Create Cube", "Create Trapezoid", "-", "Create Node", "Create MacroNode",
            "Create Center of Mass", "Create Edges", "Create Muscle", "Create Triangle", "Create Capsule", "Create Tetrahedron",
            "-", "Connect All Edges", "Connect All Muscles",
            "-", "Generate Skeleton Muscles", "Generate Automatic Muscles…"));
        Menus.Items.Add(Menu("Window", layouts)); Menus.Items.Add(Menu("Display", toggles)); Menus.Items.Add(Menu("Mode", filters));
        Menus.Items.Add(Menu("Help", "Keybinds"));
        var version = typeof(MainView).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
        Menus.Items.Add(Menu("About", "GitHub", "Credits", "Check for Updates…", "-", new MenuItem { Header = $"Gymnast Tool Suite   {version}", IsEnabled = false }));
    }
    static Border Divider() => new() { Width = 1, Height = 22, Background = Brush.Parse("#888888"), Margin = new(3, 0) };
    void Toolbar()
    {
        string[] names = ["Modelling Mode", "-", .. modes.Take(4), "-", "Extrude", "Make Edge or Triangle", "Select Linked", "-model", .. modes.Skip(4), "-", .. displayTools.Take(2), "Trajectory Edit", .. displayTools.Skip(2), "-", .. layouts, "Show Control", "-motion", .. skins, "Onion Keys", "-", .. filters, "-", "Follow", "-motion", "Auto Physics"];
        const string runner = "M8 3.5A2.6 2.6 0 1 0 13.2 3.5A2.6 2.6 0 1 0 8 3.5Z M9 6L16 5Q18 5 20 10L18 11L16 8L14 8L14 13L20 19Q21 21 18 21L12 15L8 17L8 21H5V16L10 12L9 9L5 12L1 9L2 7L5 9Z";
        string[] icons = [
        "M4 6L12 2 20 6 12 10Z M4 6V16L12 20 20 16V6M12 10V20",
        "M3 2L8 20 11 13 18 10Z","M11 1V21M1 11H21M7 5L11 1 15 5M7 17L11 21 15 17M5 7L1 11 5 15M17 7L21 11 17 15",
        "M18 7A8 8 0 1 0 19 14M12 7H18V1","M3 12V19H10V12Z M11 11L20 2H13M20 2V9",
        "M4 18L17 5M4 12V5H11M8 2L11 5 8 8",
        "M4 17L11 4 18 17Z M4 17H18",
        "M3 15L11 6 19 15 M2 5V2H6 M16 2H20V5 M2 18V21H6 M16 21H20V18",
        "M5 11A6 6 0 1 0 17 11A6 6 0 1 0 5 11Z",
        "M6 16L16 6","M6 16L16 6","M6 16L16 6",
        "M3 13L15 3 19 19Z","M2 6L11 1 20 6V16L11 21 2 16Z M2 6L11 11 20 6M11 11V21",
        "M2 20L20 2V20Z M13 20V13H20",
        "M11 4V18M4 11H18","M4 19C4 0 18 0 18 19","M18 4V18","M11 1V21 M18 7C23 9 21 15 11 16C1 17 -2 9 7 7M3 5L8 7 5 11","M1 18L6 4H16L21 18Z M11 4V18M4 11H18","",
        runner,
        "M6 11A5 5 0 1 1 16 11A5 5 0 1 1 6 11 M11 0V4M11 18V22M0 11H4M18 11H22M3 3L6 6M16 16L19 19M3 19L6 16M16 6L19 3",
        "M1 3H21V19H1Z","M1 3H21V19H1Z M11 3V19","M1 2H21V20H1Z M11 2V20M1 11H21","M1 2H21V20H1Z M3 5H11M3 8H11M3 11H11M3 14H11","","","","","","M3 2L8 20 11 13 18 10Z","M5 11A6 6 0 1 0 17 11A6 6 0 1 0 5 11Z","M6 16L16 6","M3 13L15 3 19 19Z",
        "M8 2H2V8M14 2H20V8M2 14V20H8M14 20H20V14M6 11A5 5 0 1 0 16 11A5 5 0 1 0 6 11Z",runner];
        int i = 0;
        foreach (var n in names)
        {
            if (n.StartsWith('-'))
            {
                var divider = Divider();
                if (n == "-model") modelControls.Add(divider);
                if (n == "-motion") motionControls.Add(divider);
                Tools.Children.Add(divider);
                continue;
            }
            Canvas icon = new() { Width = 22, Height = 22 };
            var ink = Brush.Parse("#111111");
            if (n == "Capsule tool") icon.Children.Add(new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse("M6 16L16 6"), Stroke = Brushes.Gray, StrokeThickness = 11, StrokeLineCap = PenLineCap.Round });
            var blue = Brush.Parse("#3434DF");
            bool triangle = n is "Triangle tool" or "Figures Only";
            if (n == "Origin Axis")
            {
                void Axis(string path, IBrush color) => icon.Children.Add(new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse(path), Stroke = color, StrokeThickness = 2
                });
                Axis("M10 13L21 16", Brushes.Crimson);
                Axis("M10 13V1", Brushes.ForestGreen);
                Axis("M10 13L1 20", blue);
            }
            if (icons[i] != "") icon.Children.Add(new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse(icons[i]),
                Stroke = n switch
                {
                    "Auto Physics" => Brush.Parse("#408119"),
                    "Muscle" => Brushes.Crimson,
                    "Center of Mass" or "Trajectory Path" or "Angular Momentum" or "Follow" => blue,
                    _ => ink
                },
                StrokeThickness = n == "Muscle" ? 2.5 : triangle || n is "Silhouette Mode" or "Auto Physics" ? .5 : 1.6,
                Fill = n == "Auto Physics" ? Brush.Parse("#65AD23") : n is "Select" or "Silhouette Mode" or "Free Selection" ? ink : triangle ? Brushes.Gray : null
            });
            void Dot(double x, double y, double opacity = 1, bool solid = false)
            {
                var dot = new Ellipse { Width = 6, Height = 6, Stroke = n == "Trajectory Path" ? blue : ink, StrokeThickness = 1.5, Fill = solid ? ink : Brushes.White, Opacity = opacity };
                Canvas.SetLeft(dot, x - 3); Canvas.SetTop(dot, y - 3); icon.Children.Add(dot);
            }
            if (n == "Modelling Mode") { Dot(4,6); Dot(12,10,solid:true); Dot(20,6); }
            if (n == "Extrude") { Dot(4,18); Dot(17,5,solid:true); }
            if (n == "Make Edge or Triangle") { Dot(4,17); Dot(11,4); Dot(18,17); }
            if (n == "Select Linked") { Dot(3,15,solid:true); Dot(11,6,solid:true); Dot(19,15,solid:true); }
            if (n is "Edge" or "Muscle" or "Edges Only") { Dot(4, 18); Dot(18, 4); }
            if (n == "Capsule tool") { Dot(6, 16); Dot(16, 6); }
            if (triangle) { Dot(3, 13); Dot(15, 3); Dot(19, 19); }
            if (n == "Center of Mass") { Dot(4, 4); Dot(18, 4); Dot(4, 18); Dot(18, 18); }
            if (n == "Trajectory Path") { Dot(4, 19); Dot(11, 5); Dot(18, 19); }
            if (n == "Trajectory Edit")
            {
                icon.Children.Add(new Avalonia.Controls.Shapes.Path
                {
                    Data = Geometry.Parse("M2 4V18 M7 4V18 M12 4V18"), Stroke = blue, StrokeThickness = 2
                });
                Dot(18,4); Dot(18,18);
            }
            if (n == "Follow") Dot(11, 11, solid: true);
            void PoseDot(double offset, double opacity = 1)
            {
                var dot = new Ellipse { Width = 10, Height = 10, Fill = ink, Opacity = opacity };
                Canvas.SetLeft(dot, 6 + offset);
                Canvas.SetTop(dot, 6 - offset);
                icon.Children.Add(dot);
            }
            switch (n)
            {
                case "Onion off":
                    PoseDot(0);
                    break;
                case "Previous frames":
                    PoseDot(-3, .32);
                    PoseDot(3);
                    break;
                case "Previous and next":
                    PoseDot(-5, .32);
                    PoseDot(5, .32);
                    PoseDot(0);
                    break;
                case "Onion Keys":
                    PoseDot(-5, .28);
                    PoseDot(5, .28);
                    icon.Children.Add(new Avalonia.Controls.Shapes.Path
                    {
                        Data = Geometry.Parse("M11 4L18 11L11 18L4 11Z"),
                        Stroke = blue, StrokeThickness = 2, Fill = Brushes.White
                    });
                    break;
                case "Continuous":
                    PoseDot(-6, .18);
                    PoseDot(-2, .28);
                    PoseDot(2, .4);
                    PoseDot(6);
                    break;
            }
            var b = Btn("", () => Run(n)); b.Content = new Viewbox { Width = 17, Height = 17, Child = icon }; b.Padding = new(3);
            Hints.Tool(b,n);
            Avalonia.Automation.AutomationProperties.SetName(b,n);
            buttons[n] = b;
            if (n == "Trajectory Path")
            {
                b.Width = 35;
                b.HorizontalContentAlignment = HorizontalAlignment.Center;
                var group = new Grid { Children = { b, MakeTrailLock() } };
                // Keep the lock visible when the pointer crosses onto it.
                group.PointerEntered += (_,_) => ShowTrailLock(true);
                group.PointerExited += (_,_) => ShowTrailLock(lockedModel != null);
                Tools.Children.Add(group);
            }
            else Tools.Children.Add(b);
            if (n is "Extrude" or "Make Edge or Triangle" or "Select Linked") modelControls.Add(b);
            if (MotionOnly(n)) motionControls.Add(Tools.Children[^1]);
            i++;
        }
        foreach (var control in modelControls) control.IsVisible = false;
    }
}
