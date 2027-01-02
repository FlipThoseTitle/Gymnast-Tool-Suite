namespace Gymnast_Tool_Suite.Views;

public partial class KeybindsWindow : Window
{
    static readonly (string Section, string Keys, string Action)[] bindings =
    [
        ("Modelling", "Tab", "Enter or Leave Modelling Mode"),
        ("Modelling", "E", "Extrude Nodes, Edges or Faces and Move Immediately"),
        ("Modelling", "F", "Fill 2 / 3 / 4 Corners with an Edge / Triangle / Triangulated Quad"),
        ("Modelling", "L", "Select Linked Geometry"),
        ("Modelling", "G / R / S", "Move, Rotate or Scale with the Mouse"),
        ("Modelling", "X / Y / Z", "Lock a Transform to a World Axis. Press Again to Unlock"),
        ("Modelling", "Left Click / Enter", "Confirm Transform"),
        ("Modelling", "Right Click / Esc", "Cancel Transform"),
        ("Modelling", "1 / 2 / 3 / 0", "Select Nodes / Edges / Triangle Faces / All Types"),
        ("Modelling", "A / Alt + A", "Select All in Filter / Deselect All"),
        ("Modelling", "Shift + D", "Duplicate and Move Immediately"),
        ("Modelling", "X", "Delete Selected Elements Outside a Transform"),
        ("Modelling", ". / Numpad .", "Frame Selection in Active View (All if Empty)"),
        ("Modelling", "Home", "Frame All Views"),
        ("Modelling", "Right Drag", "Orbit with Right Drag, Shift to Pan, Ctrl to Zoom"),
        ("Modelling", "Numpad 1 / 3 / 7", "Front / Right / Top, Ctrl for Opposite"),
        ("Modelling", "Numpad 5", "Toggle Orthographic / Perspective"),
        ("Modelling", "Ctrl + I", "Invert Visible Selection in Current Filter"),
        ("Modelling", "Shift + X / Y / Z", "Exclude Axis During Move or Scale. C Clears Constraints"),
        ("Modelling", "Digits / − / . / Back", "Type Distance, Degrees or Positive Scale. Backspace Edits"),
        ("Modelling", "G X −2 / R Y 90", "Move −2 on X or Rotate 90° about Y. Enter Confirms"),
        ("Modelling", "E 5 / S .5", "Extrude Faces 5 Along Normal or Scale to Half Size"),
        ("Modelling", "Ctrl / Shift Drag", "Snap to 1 Unit, 5° or 0.1× / Adjust at One Tenth Speed"),
        ("File", "Ctrl + N", "New Scene"),
        ("File", "Ctrl + O", "Open Scene"),
        ("File", "Ctrl + S", "Save"),
        ("File", "Ctrl + Shift + S", "Save As"),
        ("Edit", "Ctrl + Z", "Undo"),
        ("Edit", "Ctrl + Y", "Redo"),
        ("Edit", "Ctrl + Shift + Z", "Redo"),
        ("Edit", "Ctrl + A", "Select All Elements in the Current Mode"),
        ("Edit", "Ctrl + C", "Copy Selected Elements"),
        ("Edit", "Ctrl + X", "Cut Selected Elements"),
        ("Edit", "Ctrl + V", "Paste Elements"),
        ("Edit", "Ctrl + D", "Duplicate Selected Elements"),
        ("Edit", "Delete", "Delete Selected Elements, Source or Model"),
        ("Hierarchy", "Shift + Click", "Select a Range of Visible Rows"),
        ("Hierarchy", "Ctrl + Click", "Toggle an Individual Row"),
        ("Hierarchy", "Shift + Click Arrow", "Collapse or Expand This Branch and All Its Children"),
        ("Edit", "F", "Toggle Fixed on Selected Nodes, Edges, Cubes and Trapezoids"),
        ("Edit", "C", "Toggle Collisible on Nodes, Edges, Muscles, Triangles, Capsules, Cubes and Trapezoids"),
        ("Edit", "H", "Hide or Show the Selected Model, Sources or Elements"),
        ("Tools", "Q", "Select"),
        ("Tools", "Left Drag", "With Select, Drag an Element to Move It or Its Selection"),
        ("Tools", "W", "Move"),
        ("Tools", "E", "Rotate a Single Edge, Muscle or Capsule Locally, or a Group Globally"),
        ("Tools", "R", "Scale Edge or Muscle Length, Capsule Radii, or a Group on Global Axes"),
        ("Tools", "1 / 2 / 3", "Node / Edge / Muscle"),
        ("Tools", "4 / 5", "Capsule / Triangle"),
        ("Tools", "6 / 7", "Cube / Trapezoid"),
        ("Tools", "Enter / Esc", "Finish Drawing and Return to Select"),
        ("Tools", "Three Clicks", "Choose Three Nodes to Create One Triangle"),
        ("Tools", "Middle Drag", "Drag Anywhere to Move (Select or Move), Rotate Freely (Rotate), or Scale Uniformly (Scale)"),
        ("Tools", "Ctrl + Drag", "Move or rotate freely without edge constraints. Scale a trapezoid freely to change its slope."),
        ("Tools", "Shift + Drag", "Keep a Capsule’s White Margin Handle between 0 and 1"),
        ("Tools", "Shift + Drag", "Fine Adjustment on a Numeric Label"),
        ("Tools", "Enter / Esc", "Apply or Cancel an Attribute Edit"),
        ("Display", "Shift + 1", "Show or Hide the Center of Mass"),
        ("Display", "Shift + 2", "Show or Hide the Trajectory Path"),
        ("Display", "Shift + 3", "Show or Hide Angular Momentum"),
        ("Display", "Shift + 4", "Show or Hide the Grid"),
        ("Display", "Shift + 5", "Show or Hide the Origin Axes"),
        ("Display", "Shift + 6", "Toggle Silhouette Mode"),
        ("Display", "Shift + 7", "Show or Hide Shadows"),
        ("Viewport", "G", "Frame All"),
        ("Viewport", "Right Drag", "Orbit"),
        ("Viewport", "Shift + Right Drag", "Pan"),
        ("Viewport", "Ctrl + Right Drag", "Zoom"),
        ("Viewport", "Wheel", "Zoom"),
        ("Viewport", "Shift + Click", "Toggle an Element in the Selection"),
        ("Viewport", "Left Drag", "Box Select from Empty Space"),
        ("Viewport", "Shift + Left Drag", "Extend a Box Selection"),
        ("Viewport", "Shift + Double-Click", "Add a Node Branch or Center of Mass and Its Children to the Selection"),
        ("Viewport", "Double-Click", "Select Higher Ranks or the Center of Mass and Its Children"),
        ("Viewport", "Right Click", "Open the Context Menu"),
        ("Timeline", "Ctrl + T", "Toggle Stretch Interval on a Continuous Selection"),
        ("Timeline", "Esc", "Cancel a Tween or Motion Edit"),
        ("Timeline", "Wheel", "Scroll Horizontally"),
        ("Timeline", "Shift + Wheel", "Zoom in or Out at the Pointer"),
        ("Timeline", "Space", "Play or Pause"),
        ("Timeline", "Left / Right", "Previous or Next Frame"),
        ("Timeline", "Shift + Left / Right", "Previous or Next Keyframe"),
        ("Timeline", "Right Click Play", "Change Playback Speed"),
        ("Timeline", "I", "Set Keyframe or Remove a Fully Keyed Selection"),
        ("Timeline", "Left Drag", "Scrub the Ruler or Select a Range on a Layer"),
        ("Timeline", "Shift + Click", "Select a Range from the Last Clicked Frame"),
        ("Timeline", "Ctrl + Click", "Toggle Individual Frames"),
        ("Timeline", "Middle Drag", "Move Selected Keys"),
        ("Timeline", "Alt + Drag", "Duplicate Selected Interval"),
        ("Timeline", "Right Click", "Set Interpolation from a Key or Mark a Ragdoll Interval"),
        ("Timeline", "Ctrl + C", "Copy Selected Keys"),
        ("Timeline", "Ctrl + X", "Cut Selected Keys"),
        ("Timeline", "Ctrl + V", "Paste Keys at the Playhead"),
        ("Timeline", "Ctrl + D", "Duplicate Selected Keys After the Selection"),
        ("Timeline", "Delete", "Delete Selected Keys"),
        ("Timeline", "Right Click", "Open Layer or Keyframe Actions")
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
