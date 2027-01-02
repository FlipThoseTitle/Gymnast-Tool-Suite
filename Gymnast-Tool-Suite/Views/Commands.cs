using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Platform.Storage;
namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    const string link = "https://github.com/FlipThoseTitle/Gymnast-Tool-Suite";
    async Task<bool> Confirm() => !Dirty() || await Dialog("Unsaved Changes", "Discard changes to this scene?", "Discard");
    async Task<bool> Dialog(string title, string message, string? yes = null, Control? input = null)
    {
        Window w = new() { Title = title, Width = 410, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        StackPanel box = new() { Margin = new(20), Spacing = 14 };
        box.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        if (input != null) box.Children.Add(input);
        StackPanel row = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 10 };
        if (yes != null) row.Children.Add(Btn("Cancel", () => w.Close(false)));
        var ok = Btn(yes ?? "OK", () => w.Close(true)); ok.Classes.Add("active"); row.Children.Add(ok);
        box.Children.Add(row); w.Content = box; return await w.ShowDialog<bool>(Owner);
    }
    internal async void Run(string n)
    {
        try
        {
            if (n == "Modelling Mode") { ToggleModelling(); return; }
            if (n is "Extrude" or "Duplicate and Move" or "Make Edge or Triangle" or "Select Linked" or "Deselect") { ModelCommand(n); return; }
            if (ModellingMode && (MotionOnly(n) || n is "Key" or "Play" or "Prev" or "Next" or "Stretch Interval"
                or "Copy Pose" or "Paste Pose" or "Mirror Pose" or "Paste Mirrored Pose" or BakeRagdollCommand)) return;
            if (n == "Generate Automatic Muscles…") await OpenMuscleWindow();
            else if (n.StartsWith("Create ", StringComparison.Ordinal) ||
                n is "Connect All Edges" or "Connect All Muscles" or "Generate Skeleton Muscles") Create(n);
            else if (modes.Contains(n)) { tool = n; chain.Clear(); cameras[0].Focus(); }
            else if (n == "Auto Physics") { OpenAutoPhysics(); return; }
            else if (n == "Follow")
            {
                if (followTarget != null) followTarget = null;
                else if (selected.Count == 1)
                {
                    followTarget = (model, selected.Single());
                    foreach (var camera in cameras) camera.ResetFollowOffset();
                }
                else return;
            }
            else if (filters.Contains(n))
            {
                var previous = filter;
                filter = n;
                if (ModellingMode && filter != filters[0]) SelectComponents(previous);
            }
            else if (layouts.Contains(n)) LayoutViews(1 << Array.IndexOf(layouts, n));
            else if (skins.Contains(n)) onion = Array.IndexOf(skins, n);
            else if (n == "Onion Keys")
            {
                onionKeysOnly = !onionKeysOnly;
                if (onionKeysOnly && onion == 0) onion = 2;
            }
            else if (n == "Onion Skin") onion = onion == 0 ? 2 : 0;
            else if (toggles.Contains(n))
            {
                if (n is "Nodes" or "Edges" or "Muscles" or "Triangle" or "Capsule")
                    foreach (var camera in cameras) camera.ResetGhosts();
                if (!show.Add(n)) show.Remove(n);
                if (n == "Trajectory Edit" && show.Contains(n)) show.Add("Trajectory Path");
                if (n == "Trajectory Path" && !show.Contains(n)) show.Remove("Trajectory Edit");
                if (n == "Show Control")
                {
                    ControlHistory.IsVisible = show.Contains(n);
                    if (!ControlHistory.IsVisible)
                    {
                        shortcuts.Clear();
                        ControlHistory.Text = "";
                    }
                }
                else if (n == "Center of Mass") foreach (var camera in cameras.Take(windows)) camera.RevealGround();
            }
            else switch (n)
                {
                    case "Delete" when selectedSources.Count > 0 && selected.Count == 0: DeleteSource(model, part); break;
                    case "Delete" when !modelSelected && selected.Count == 0: return;
                    case "Delete" when modelSelected: DeleteModel(model); break;
                    case "Quit": Owner.Close(); break;
                    case "Fit": Fit(); break;
                    case "Toggle Visibility":
                        IEnumerable<Element> targets = modelSelected ? model.Items :
                            selectedSources.Count > 0 ? selectedSources.SelectMany(source => source.Items) :
                            selectedSections.Count > 0 ? selected.Union(selectedSections.SelectMany(group =>
                                group.Source.Items.Where(item => item.Section == group.Section))).ToArray() : selected;
                        if (!targets.Any()) return;
                        Record();
                        string visible = targets.Any(x => x.F("Visible", 1) != 0) ? "0" : "1";
                        foreach (var element in targets) element["Visible"] = visible;
                        RefreshPanels(true, reveal: false);
                        return;
                    case "Key": await KeyPose(); break;
                    case BakeRagdollCommand: await KeyPose(bakeRagdoll: true); break;
                    case "Play": Play(); break;
                    case "Prev": Stop(); Seek(scene.Frame - 1); timeline.Follow(); break;
                    case "Next": Stop(); Seek(scene.Frame + 1); timeline.Follow(); break;
                    case "Stretch Interval": ToggleStretch(); return;
                    case "Copy Pose": case "Paste Pose": case "Mirror Pose": case "Paste Mirrored Pose":
                        PoseCommand(n);
                        return;
                    case "Undo":
                    case "Redo":
                        NavigateHistory(n == "Undo");
                        break;
                    case "GitHub":
                        if (await Dialog("GitHub", $"Open the Gymnast Tool Suite GitHub page in your browser?\n\n{link}", "Open"))
                            await Owner.Launcher.LaunchUriAsync(new Uri(link));
                        break;
                    case "Check for Updates…":
                        await Owner.Launcher.LaunchUriAsync(new Uri(link + "/releases/latest"));
                        break;
                    case "Keybinds": await new KeybindsWindow().ShowDialog(Owner); break;
                    case "Credits": await Dialog(n, "Gymnast Tool Suite · FlipThoseTitle\nBuilt with Avalonia and AssimpNetter.\nVector and Shadow Fight 2 are games by Nekki."); break;
                    case "Preferences…":
                        Stop();
                        var settings = new PreferencesWindow(scene.Fps, sun, cameras[0].Renderer, ImportOptions);
                        var original = sun;
                        settings.Sphere.RequestFrame = RequestFrame;
                        settings.Preview = value => { sun = value; UpdateFrame(); };
                        bool applied = await settings.ShowDialog<bool>(Owner);
                        sun = applied ? settings.Direction : original;
                        if (applied && ImportOptions != settings.AnimationImport)
                        {
                            AnimationPreferences.Save(AnimationPreferences.FilePath, settings.AnimationImport);
                            ImportOptions = settings.AnimationImport;
                        }
                        if (applied && scene.Fps != settings.Fps)
                        {
                            Record();
                            scene.Fps = settings.Fps;
                            ResetPhysics();
                            UpdateTitle();
                        }
                        break;
                    case "Cut": case "Copy": case "Paste": case "Delete": case "Duplicate": case "Select All": Edit(n); break;
                    default: await Files(n); break;
                }
            Draw();
        }
        catch (Exception ex) { await Dialog("Gymnast Tool Suite", ex.Message); }
    }
    async Task Files(string n)
    {
        Stop(); var storage = Owner.StorageProvider;
        bool open = n is "Open…" or "Model…" or "Add into Model…" or "Animation…";
        string ext = n switch { "Model…" or "Add into Model…" => "xml;obj;fbx", "Animation…" => "bin;bytes", "New Scene" or "Save" or "Save As…" or "Open…" => "gts", "Active XML Only" => "xml", _ => n.ToLowerInvariant() };
        static FilePickerFileType Filter(string label, params string[] extensions) =>
            new(label) { Patterns = extensions.Select(x => "*." + x).ToArray() };
        var extensions = ext.Split(';');
        var type = Filter(ext switch
        {
            "gts" => "Gymnast Tool Suite",
            "xml;obj;fbx" => "Model Files",
            "bin;bytes" => "Animation Files",
            _ => ext.ToUpperInvariant()
        }, extensions);
        List<FilePickerFileType> filters = [type];
        if (extensions.Length > 1)
            foreach (var extension in extensions)
                filters.Add(Filter(extension.ToUpperInvariant(), extension));
        string? path = null;
        if (n is "New Scene" or "Open…" && !await Confirm()) return;
        if (open) path = (await storage.OpenFilePickerAsync(new() { Title = n, FileTypeFilter = filters, AllowMultiple = false })).FirstOrDefault()?.TryGetLocalPath();
        else if (n != "New Scene") path = n == "Save" && file != null ? file : (await storage.SaveFilePickerAsync(new() { Title = n, DefaultExtension = ext, FileTypeChoices = [type], SuggestedFileName = Path.GetFileNameWithoutExtension(ext == "gts" ? file ?? "Untitled" : part.Name) + "." + ext }))?.TryGetLocalPath();
        if (path == null && n != "New Scene") return;
        if (n is "New Scene" or "Open…")
        {
            var data = path == null ? new SceneData() : SceneData.Read(File.ReadAllText(path));
            file = path; undo.Clear(); redo.Clear(); SetTrailLock(null,[]); Restore(data); saved = scene.Save(); Fit();
        }
        else if (n is "Model…" or "Add into Model…")
        {
            var p = Formats.Load(path!); var m = model;
            bool empty = m.Parts.Count == 1 && part.IsPlaceholder;
            if (!empty && n == "Model…") m = new() { Name = Model.Unique(scene.Models.Select(x => x.Name).ToHashSet(), "Model "), Parts = [] };
            if (!await ResolveImportNames(Owner, m, p)) return;
            var test = new Model { Parts = empty ? [] : [.. m.Parts] }; test.Merge(p); test.Positions();
            Record(); if (empty) m.Parts.Clear(); m.Merge(p); if (!scene.Models.Contains(m)) scene.Models.Add(m);
            visibleRows.Clear(); ClearTrails(); m.Apply(); contactCache.Clear(); ClampEdit(m); ResetPhysics(); foreach (var camera in cameras) camera.ResetGhosts(); SetActive(m, p); Fit();
        }
        else if (n == "Animation…")
        {
            await ImportAnimation(path!);
        }
        else if (ext == "gts")
        {
            var data = scene.Save(); Formats.Atomic(path!, p => File.WriteAllText(p, data)); file = path; saved = data; UpdateTitle();
        }
        else if (ext == "xml") Formats.Atomic(path!, p => Formats.Xml(n == "XML" ? model.Parts : [part], p));
        else if (ext is "bin" or "bytes") await ExportAnimation(path!);
        else Formats.Atomic(path!, p => Formats.WriteMesh!(model, p));
    }
}
