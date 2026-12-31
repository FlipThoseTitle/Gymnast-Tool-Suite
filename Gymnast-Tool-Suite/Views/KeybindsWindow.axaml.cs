namespace Gymnast_Tool_Suite.Views;

public partial class KeybindsWindow : Window
{
    static readonly (string Section, string Keys, string Action)[] bindings =
    [
        ("File", "Ctrl + N", "New scene"),
        ("File", "Ctrl + O", "Open scene"),
        ("File", "Ctrl + S", "Save"),
        ("File", "Ctrl + Shift + S", "Save as"),
        ("Edit", "Ctrl + Z", "Undo"),
        ("Edit", "Ctrl + Y", "Redo"),
        ("Edit", "Ctrl + Shift + Z", "Redo"),
        ("Edit", "Ctrl + A", "Select all elements in the current mode"),
        ("Edit", "Ctrl + C", "Copy selected elements"),
        ("Edit", "Ctrl + X", "Cut selected elements"),
        ("Edit", "Ctrl + V", "Paste elements"),
        ("Edit", "Ctrl + D", "Duplicate selected elements"),
        ("Edit", "Delete", "Delete selected elements, source or model"),
        ("Hierarchy", "Shift + click", "Select a range of visible rows"),
        ("Hierarchy", "Ctrl + click", "Toggle an individual row"),
        ("Hierarchy", "Shift + click arrow", "Collapse or expand this branch and all its children"),
        ("Edit", "F", "Toggle Fixed on selected nodes, edges, cubes and trapezoids"),
        ("Edit", "C", "Toggle Collisible on nodes, edges, muscles, triangles, capsules, cubes and trapezoids"),
        ("Edit", "H", "Hide or show the selected model, sources or elements"),
        ("Tools", "Q", "Select"),
        ("Tools", "Left drag", "With Select, drag an element to move it or its selection"),
        ("Tools", "W", "Move"),
        ("Tools", "E", "Rotate a single edge, muscle or capsule locally, or a group globally"),
        ("Tools", "R", "Scale edge or muscle length, capsule radii, or a group on global axes"),
        ("Tools", "1 / 2 / 3", "Node / Edge / Muscle"),
        ("Tools", "4 / 5", "Capsule / Triangle"),
        ("Tools", "6 / 7", "Cube / Trapezoid"),
        ("Tools", "Enter / Esc", "Finish drawing and return to Select"),
        ("Tools", "Three clicks", "Choose three nodes to create one triangle"),
        ("Tools", "Middle drag", "Drag anywhere to move (Select or Move), rotate freely (Rotate), or scale uniformly (Scale)"),
        ("Tools", "Ctrl + Drag", "Move or rotate freely without edge constraints. Scale a trapezoid freely to change its slope."),
        ("Tools", "Shift + Drag", "Keep a capsule’s white margin handle between 0 and 1"),
        ("Tools", "Shift + Drag", "Fine adjustment on a numeric label"),
        ("Tools", "Enter / Esc", "Apply or cancel an attribute edit"),
        ("Display", "Shift + 1", "Show or hide the center of mass"),
        ("Display", "Shift + 2", "Show or hide the trajectory path"),
        ("Display", "Shift + 3", "Show or hide angular momentum"),
        ("Display", "Shift + 4", "Show or hide the grid"),
        ("Display", "Shift + 5", "Show or hide the origin axes"),
        ("Display", "Shift + 6", "Toggle silhouette mode"),
        ("Display", "Shift + 7", "Show or hide shadows"),
        ("Viewport", "G", "Frame all"),
        ("Viewport", "Right drag", "Orbit"),
        ("Viewport", "Shift + Right drag", "Pan"),
        ("Viewport", "Ctrl + Right drag", "Zoom"),
        ("Viewport", "Wheel", "Zoom"),
        ("Viewport", "Shift + Click", "Toggle an element in the selection"),
        ("Viewport", "Left drag", "Box select from empty space"),
        ("Viewport", "Shift + Left drag", "Extend a box selection"),
        ("Viewport", "Shift + Double-click", "Add a node branch or center of mass and its children to the selection"),
        ("Viewport", "Double-click", "Select higher ranks or the center of mass and its children"),
        ("Viewport", "Right click", "Open the context menu"),
        ("Timeline", "Wheel", "Scroll horizontally"),
        ("Timeline", "Shift + Wheel", "Zoom in or out at the pointer"),
        ("Timeline", "Space", "Play or pause"),
        ("Timeline", "Left / Right", "Previous or next frame"),
        ("Timeline", "I", "Set Keyframe or remove a fully keyed selection"),
        ("Timeline", "Left drag", "Scrub the ruler or select a range on a layer"),
        ("Timeline", "Shift + Click", "Select a range from the last clicked frame"),
        ("Timeline", "Ctrl + Click", "Toggle individual frames"),
        ("Timeline", "Middle drag", "Move selected keys"),
        ("Timeline", "Right click", "Set interpolation from a key or mark a ragdoll interval"),
        ("Timeline", "Ctrl + C", "Copy selected keys"),
        ("Timeline", "Ctrl + X", "Cut selected keys"),
        ("Timeline", "Ctrl + V", "Paste keys at the playhead"),
        ("Timeline", "Ctrl + D", "Duplicate selected keys after the selection"),
        ("Timeline", "Delete", "Delete selected keys"),
        ("Timeline", "Right click", "Open layer or keyframe actions")
    ];

    public KeybindsWindow()
    {
        InitializeComponent();
        Done.Click += (_, _) => Close();
        Categories.ItemsSource = bindings.Select(b => b.Section).Distinct().Prepend("All").ToArray();
        Categories.SelectionChanged += (_, _) => Populate();
        Search.TextChanged += (_, _) => { Categories.SelectedIndex = 0; Populate(); };
        Categories.SelectedIndex = 0;
        Opened += (_, _) => Search.Focus();
    }

    void Populate()
    {
        Rows.Children.Clear();
        Scroll.Offset = default;
        string query = (Search.Text ?? "").Trim().Replace(" ", "");
        foreach (var group in bindings.GroupBy(b => b.Section))
        {
            if (Categories.SelectedIndex > 0 && group.Key != Categories.SelectedItem as string) continue;
            bool title = true;
            foreach (var b in group)
            {
                if (!(b.Keys + " " + b.Action + " " + b.Section).Replace(" ", "").Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                if (title)
                {
                    Rows.Children.Add(new TextBlock { Text = group.Key, FontWeight = FontWeight.SemiBold,
                        FontSize = 14, Foreground = Brush.Parse("#24466E"), Margin = new(6, 10, 0, 4) });
                    title = false;
                }
                var keys = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                foreach (var token in b.Keys.Split(" + "))
                {
                    if (keys.Children.Count != 0) keys.Children.Add(new TextBlock { Text = "+", VerticalAlignment = VerticalAlignment.Center });
                    keys.Children.Add(new Border { Classes = { "key" }, Child = new TextBlock { Text = token, HorizontalAlignment = HorizontalAlignment.Center } });
                }
                var action = new TextBlock { Text = b.Action, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(action, 1);
                Rows.Children.Add(new Border { Classes = { "binding" }, Background = Brushes.Transparent, Padding = new(6, 3),
                    Child = new Grid { ColumnDefinitions = new("164,*"), Children = { keys, action } } });
            }
        }
        if (Rows.Children.Count == 0) Rows.Children.Add(new TextBlock { Text = "No matching keybinds.", Margin = new(6, 12) });
    }
}
