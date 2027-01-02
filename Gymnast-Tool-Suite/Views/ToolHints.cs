namespace Gymnast_Tool_Suite.Views;

// The application template creates the visuals only when a tip is shown.
public sealed record ToolHint(string Title, string Detail)
{
    public bool HasDetail => Detail.Length > 0;
    public override string ToString() => HasDetail ? Title + "\n" + Detail : Title;
}

internal static class Hints
{
    internal static void Set(Control control, string title, string detail = "")
    {
        if (ToolTip.GetTip(control) is ToolHint old && old.Title == title && old.Detail == detail) return;
        ToolTip.SetTip(control,new ToolHint(title,detail));
    }

    internal static void Tool(Control control, string name, bool modelling = false)
    {
        var (title,detail) = name switch
        {
            "Modelling Mode" => ("Modelling Mode (Tab)", "Reshape the model and update rest lengths without recording pose keys. Press Tab again to return to animation."),
            "Extrude" => ("Extrude (E)", "Faces follow their normal. Type a distance or move the mouse. X, Y or Z locks an axis. C clears constraints. Enter confirms. Esc cancels."),
            "Make Edge or Triangle" => ("Fill (F)", "Select two nodes for an edge, three for a triangle or four convex coplanar corners for two triangles."),
            "Select Linked" => ("Select Linked (L)", "Expand the selection along edges and triangles, including their capsules."),
            "Select" => ("Select (Q)", "Click an object or drag a box around several. Shift-click to add or remove one."),
            "Move" => ("Move (W)", "Drag an arrow to move along one axis. Drag the center to move freely."),
            "Rotate" => ("Rotate (E)", "Drag a ring to turn around one axis. Drag inside the circle to turn freely."),
            "Scale" => ("Scale (R)", "Drag an axis handle to resize in one direction. Drag the center to resize evenly."),
            "Node" => ("Add a Node (1)", "Click in the scene to place a point you can move and connect."),
            "Edge" => ("Draw Edges (2)", "Click two nodes to connect them. Click more nodes to continue the chain. Press Esc to finish."),
            "Muscle" => ("Draw Muscles (3)", "Click two nodes to help keep them a set distance apart during physics. Press Esc to finish."),
            "Triangle tool" => ("Draw a Triangle (5)", "Click three existing nodes to make a face. To place a new triangle in empty space, use Create Triangle in the Create menu."),
            "Capsule tool" => ("Add a Capsule (4)", "Hover over an edge to preview the shape, then click to place it. You can use the same edge again."),
            "Cube" or "Create Cube" => ("Add a Cube (6)", "Click in the scene to place a solid block. To make it fall, turn off Fixed in Attributes and turn on physics."),
            "Trapezoid" or "Create Trapezoid" => ("Add a Trapezoid (7)", "Click to place a ramp. Hold Ctrl while scaling to change its slope. To let it fall, turn off Fixed and turn on physics."),
            "Nodes" => ("Show Nodes","Show or hide the points you use to pose the model."),
            "Edges" => ("Show Edges","Show or hide the links that connect nodes."),
            "Muscles" => ("Show Muscles","Show or hide the links that help limit joint movement."),
            "Triangle" => ("Show Triangles","Show or hide triangular faces."),
            "Capsule" => ("Show Capsules","Show or hide the rounded shapes around edges and muscles."),
            "Onion Skin" => ("Compare Poses","Show or hide faint copies of nearby poses. Use the dot buttons on the toolbar to choose which poses appear."),
            "Center of Mass" => ("Center of Mass", "Show or hide the point where the model balances."),
            "Trajectory Edit" => ("Trajectory Edit", "Turn off physics and select a point. Drag a dot to change its path or Shift-click for a jump arc. This changes the selected frames, or the whole clip if none are selected."),
            "Trajectory Path" => ("Motion Path", "Show or hide the path of selected points across the animation."),
            "Angular Momentum" => ("Angular Momentum", "Show or hide the guide for the model’s spin."),
            "Grid" => ("Ground Grid", "Show or hide the grid used to line up objects."),
            "Origin Axis" => ("Origin Axes", "Show where X, Y and Z start at zero and which way they point."),
            "Silhouette Mode" => ("Silhouette Mode", "Switch to a solid outline to check how clearly the pose reads."),
            "Shadow" => ("Shadows", "Show or hide shadows on the ground. Change the light direction in Preferences."),
            "Show Control" => ("Shortcut History", "Show or hide the keys you recently pressed."),
            "1 Window" => ("One View", "Use the full workspace for one view of the scene."),
            "2 Windows" => ("Two Views", "Compare the same scene from two angles."),
            "4 Windows" => ("Four Views", "See the same scene from four angles at once."),
            "Onion off" => ("Hide Other Poses", "Show only the current frame."),
            "Previous frames" => ("Previous Pose", "Overlay a faint copy of the previous pose."),
            "Previous and next" => ("Neighboring Poses", "Show faint copies of the previous and next poses."),
            "Auto Physics" => ("Auto Physics", "Preview corrections in green. Choose Apply or Cancel in the Physics tab."),
            "Onion Keys" => ("Keyframes Only", "Show only key poses from the active layer. Click again to include the frames between them."),
            "Continuous" => ("All Poses", "Overlay poses from the selected frames. Clear the selection to see the whole animation."),
            "Free Selection" => ("Select Any Object", "Remove the selection filter so you can pick any visible object."),
            "Nodes Only" => ("Select Nodes", "Pick only points in the scene. Choose Free Selection to pick other objects again."),
            "Edges Only" => ("Select Links", "Pick only edges and muscles. Choose Free Selection to pick other objects again."),
            "Figures Only" => ("Select Shapes", "Pick only triangles, capsules, cubes and trapezoids. Choose Free Selection to pick other objects again."),
            "Follow" => ("Follow an Object", "Select one object, then click here to keep it in view."),
            "Create Node" => ("Create a Node", "Click in the scene to place a point you can move and connect."),
            "Create MacroNode" => ("Create a MacroNode", "Select nodes first to make a point that follows them. With none selected, click to place a point on its own."),
            "Create Center of Mass" => ("Create a Balance Point", "The center follows the mass of all physical nodes in the model. Drag it to move the body. Selected nodes define its child list."),
            "Create Edges" => ("Connect Nodes in Order", "Select two or more nodes to join them in a chain. With fewer selected, click to place a new edge."),
            "Create Muscle" => ("Create a Muscle", "Select two nodes to link them. On a chain, each muscle spans one joint. With fewer than two nodes, click to place a new pair."),
            "Create Triangle" => ("Create Triangles", "Select three nodes for one face. More nodes create a face for every group of three. With fewer, click to place a complete triangle."),
            "Create Tetrahedron" => ("Create a Tetrahedron", "Select regular nodes to enclose them in one tetrahedron and convert them to MacroNodes that follow its corners. With none selected, click to place the pivot."),
            "Create Capsule" => ("Create Capsules", "Add one per selected edge or muscle. Select two nodes to use or create an edge, or click to place a new capsule."),
            "Connect All Edges" or "Connect All Muscles" => (name, "Connect every pair of selected nodes that has no link yet. This can make joints too stiff to bend."),
            "Generate Automatic Muscles…" => ("Preview Automatic Muscles", "Suggest muscles from the existing edges. Adjust how freely joints bend before you apply the changes."),
            "Generate Skeleton Muscles" => ("Add Standard Muscles", "Add missing links to the active XML using the 70-pair Vector and Shadow Fight 2 pattern. Node names must match."),
            _ => (name,"")
        };
        int displayIndex = Array.IndexOf(MainView.displayTools,name);
        if (displayIndex >= 0) title += $" (Shift+{displayIndex+1})";
        if (modelling) title = name switch
        {
            "Select" => "Select",
            "Move" => "Move (G)",
            "Rotate" => "Rotate (R)",
            "Scale" => "Scale (S)",
            "Node" or "Edge" or "Muscle" => title[..title.LastIndexOf('(')].TrimEnd(),
            "Free Selection" => title + " (0)",
            "Nodes Only" => title + " (1)",
            "Edges Only" => "Select Edges (2)",
            "Figures Only" => "Select Triangle Faces (3)",
            _ => title
        };
        if (modelling && name is "Nodes Only" or "Edges Only" or "Figures Only")
            detail = "Switch between nodes, edges and triangle faces with 1, 2 and 3. Press 0 to select any element.";
        if (modelling && name is "Move" or "Rotate" or "Scale")
            detail += " Type a value or move the mouse. X/Y/Z locks an axis. Ctrl snaps and Shift slows movement. Enter confirms. Esc cancels.";
        Set(control,title,detail);
        ToolTip.SetShowOnDisabled(control,true);
    }
}
