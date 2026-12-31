using System.Threading;
using System.Threading.Tasks;

namespace Gymnast_Tool_Suite.Views;

internal partial class MuscleWindow : Window
{
    public MuscleWindow()
    {
        InitializeComponent();
        Hints.Set(FitRig,"Fit the preview","Zoom to show all the nodes you chose.");
        Hints.Set(Scope,"Choose where to add muscles","Use the selected nodes or all nodes in the active XML file.");
        Hints.Set(Rigidity,"Joint stiffness","Move left for more freedom to bend. Move right to allow more muscles.");
        Hints.Set(Preserve,"Keep existing muscles","Leave this on to keep your work. Turning it off allows existing muscles to be replaced or removed.");
        Hints.Set(Mobility,"Keep joints flexible","Limit new connections that could stop a joint from bending.");
        Hints.Set(Structure,"Choose a structure","Start with Automatic. Try Flexible chain for limbs or Firm frame for a shape that should stay rigid.");
        Hints.Set(Stability,"Resist stretching","Increase this if the shape stretches or folds too easily.");
        Hints.Set(Symmetry,"Match both sides","Try to add matching muscles on the left and right.");
        Hints.Set(Physics,"Test a fall","Check how the selected area falls from three angles before you apply the changes.");
        Hints.Set(ConfirmRemoval,"Confirm replacement","Check the preview first. Generating will replace or remove the muscles marked for change.");
        Hints.Set(Preview,"Preview links","Show or hide the proposed changes without editing your model.");
        Hints.Set(Generate,"Apply muscle changes","Review the preview and counts first. Click to apply the changes to your model.");
    }
}

public partial class MainView
{
    MuscleWindow? muscleWindow;
    CancellationTokenSource? muscleJob;
    internal bool MusclePreviewOpen => muscleWindow != null;
    internal MusclePlan? MusclePreview { get; private set; }

    async Task OpenMuscleWindow()
    {
        if (muscleWindow != null) return;
        Stop();
        var chosen = selected.Where(n => n.Type == "Node").Select(n => n.Name).ToHashSet();
        int count = part.Nodes.Count(n => n.Type == "Node");
        var panel = new MuscleWindow();
        var camera = new Viewport(this,0) { IsMusclePreview = true, IsHitTestVisible = false, Focusable = false, Margin = new(0) };
        panel.Navigation.Child = camera;
        int modelIndex = scene.Models.IndexOf(model), sourceIndex = model.Parts.IndexOf(part);
        string snapshot = scene.Save();
        panel.Scope.ItemsSource = new[] { $"Selected nodes ({chosen.Count})", $"Active XML ({count} nodes)" };
        panel.Scope.SelectedIndex = chosen.Count >= 3 ? 0 : 1;

        panel.Structure.ItemsSource = new[] { "Automatic", "Flexible chain", "Firm frame" };
        panel.Structure.SelectedIndex = 0;
        muscleWindow = panel;
        void FitPreview()
        {
            var points = panel.Scope.SelectedIndex == 0
                ? selected.Where(n => n.Type == "Node") : part.Nodes;
            camera.FitPoints(points.Select(n => n.Position).ToList());
            camera.InvalidateVisual();
        }
        panel.Opened += (_,_) => panel.Scope.Focus();
        camera.SizeChanged += (_,_) => FitPreview();
        panel.FitRig.Click += (_,_) => FitPreview();
        panel.Closed += (_,_) =>
        {
            muscleWindow = null;
            muscleJob?.Cancel();
            muscleJob = null;
            MusclePreview = null;
            Draw();
        };
        MusclePlan? result = null;
        void EnableGenerate() => panel.Generate.IsEnabled = result != null &&
            (result.Add.Length > 0 || result.Remove.Length > 0) &&
            (result.Remove.Length == 0 || panel.ConfirmRemoval.IsChecked == true);
        void Preview(bool visible)
        {
            MusclePreview = visible ? result : null;
            panel.Preview.Content = visible ? "Hide links" : "Show links";
            panel.Legend.IsVisible = visible || panel.ExistingKey.IsVisible;
            panel.AddKey.IsVisible = visible && result!.Add.Length > result.Replacements.Count;
            panel.RemoveKey.IsVisible = visible && result!.Remove.Length > result.Replacements.Count;
            panel.ReplaceKey.IsVisible = visible && result!.Replacements.Count > 0;
            camera.InvalidateVisual();
            Draw();
        }
        async void Calculate()
        {
            if (muscleWindow != panel) return;
            muscleJob?.Cancel();
            using var job = new CancellationTokenSource();
            muscleJob = job;
            result = null;
            panel.ConfirmRemoval.IsChecked = false;
            panel.ConfirmRemoval.IsVisible = false;
            panel.Preview.IsEnabled = false;
            EnableGenerate();
            panel.ExistingKey.IsVisible = false;
            Preview(false);
            var options = new MuscleOptions((int)Math.Round(panel.Rigidity.Value),(int)Math.Round(panel.Stability.Value),
                panel.Preserve.IsChecked == true,panel.Mobility.IsChecked == true,panel.Symmetry.IsChecked == true,
                panel.Physics.IsChecked == true,(RigStructure)panel.Structure.SelectedIndex);
            var scope = panel.Scope.SelectedIndex == 0 ? chosen : null;
            panel.SourceLabel.Text = (scope == null && chosen.Count is 1 or 2
                ? "Fewer than three nodes selected. Using the whole XML. " : "") + $"New muscles go in {part.Name}.";
            panel.StructureHelp.Text = options.Structure switch
            {
                RigStructure.FlexibleChain => "Use fewer, shorter links for ropes and flexible limbs.",
                RigStructure.Frame => "Allow more links to hold a shape together.",
                _ => "Balance support and movement based on the existing edges."
            };
            panel.RigidityValue.Text = $"{options.Rigidity}%";
            panel.StabilityValue.Text = $"{options.Stability}%";
            panel.ReplaceNote.IsVisible = !options.Preserve;
            panel.Busy.IsVisible = true;
            panel.Summary.Text = options.Physics ? "Checking the rig and testing falls…" : "Checking the rig…";
            panel.Details.Text = "";
            try
            {
                await Task.Delay(180,job.Token);
                var plan = await Task.Run(() =>
                {
                    var copy = SceneData.Read(snapshot).Models[modelIndex];
                    return AutomaticMuscles.Plan(copy,copy.Parts[sourceIndex],scope,options,job.Token);
                },job.Token);
                if (muscleJob != job) return;
                result = plan;
                panel.Details.Text = $"{plan.Chains} chains · {plan.Branches} branch points · {plan.Clusters} rigid triangles\n" +
                    $"{plan.MirrorPairs} mirrored pairs · {plan.Trials * 3} test falls";
                if (plan.BodyLinks > 0)
                    panel.SourceLabel.Text = $"Recognized the body skeleton in {part.Name}. Using up to {plan.BodyLinks} matching muscle paths. Attached extras are kept.";
                bool changes = plan.Add.Length + plan.Remove.Length > 0;
                int replacements = plan.Replacements.Count;
                int add = plan.Add.Length - replacements, remove = plan.Remove.Length - replacements;
                panel.Generate.Content = plan.Add.Length == 0 && changes ? "Remove" : "Generate";
                panel.ConfirmRemoval.Content = plan.Add.Length == 0 ? "Remove these muscles" : "Replace existing muscles";
                panel.ExistingKey.IsVisible = plan.Kept > 0 || plan.Remove.Length > 0;
                panel.Summary.Text = changes ? $"Add {add} · Replace {replacements} · Remove {remove}" +
                    (plan.Kept > 0 ? $" · Keep {plan.Kept}" : "") :
                    options.Preserve && plan.Kept > 0 ? $"Keeping {plan.Kept} existing muscles. Clear “Keep existing muscles” to preview a new layout." :
                    options.Rigidity == 0 ? "Increase rigidity to suggest muscles." :
                    plan.Trials > 0 ? "Extra muscles didn’t improve the test falls. Try increasing stability." :
                    plan.Candidates > 0 ? "No room for extra links without restricting movement. Try a different chain." :
                    "No open links fit these settings. Try a longer chain with fewer existing links.";
                if (plan.Protected > 0) panel.Summary.Text += $"  {plan.Protected} protected.";
                panel.ConfirmRemoval.IsVisible = plan.Remove.Length > 0;
                panel.Preview.IsEnabled = changes;
                Preview(changes);
                EnableGenerate();
            }
            catch (OperationCanceledException) when (job.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (muscleJob == job) panel.Summary.Text = ex.Message;
            }
            finally
            {
                if (muscleJob == job) { muscleJob = null; panel.Busy.IsVisible = false; }
            }
        }

        panel.Preview.Click += (_,_) => Preview(MusclePreview == null);
        panel.Cancel.Click += (_,_) => panel.Close();
        panel.ConfirmRemoval.IsCheckedChanged += (_,_) => EnableGenerate();
        panel.Generate.Click += (_,_) =>
        {
            if (muscleWindow != panel || result == null || !panel.Generate.IsEnabled) return;
            var plan = result;
            if (scene.Save() != snapshot || scene.Models[modelIndex] != model || model.Parts[sourceIndex] != part)
            {
                panel.Summary.Text = "The model changed. Cancel and reopen the tool for a fresh preview.";
                panel.Generate.IsEnabled = false;
                result = null;
                Preview(false);
                return;
            }
            Record();
            var remove = plan.Remove.Select(n => n.Name).ToHashSet();
            part.Items.RemoveAll(n => remove.Contains(n.Name));
            part.Items.AddRange(plan.Add);
            selected = [.. plan.Add];
            selectedSections.Clear(); selectedSources.Clear(); modelSelected = false;
            joint = null; chain.Clear(); tool = "Select"; show.Add("Muscles");
            panel.Close();
            Refresh();
        };
        panel.Rigidity.ValueChanged += (_,_) => Calculate();
        panel.Stability.ValueChanged += (_,_) => Calculate();
        panel.Structure.SelectionChanged += (_,_) => Calculate();
        panel.Scope.SelectionChanged += (_,_) => { FitPreview(); Calculate(); };
        foreach (var toggle in new[] { panel.Preserve, panel.Mobility, panel.Symmetry, panel.Physics })
            toggle.IsCheckedChanged += (_,_) => Calculate();

        Point last = default;
        panel.Navigation.PointerWheelChanged += (_,e) =>
        {
            camera.ZoomWheel(e.Delta.Y);
            e.Handled = true;
        };
        panel.Navigation.PointerPressed += (_,e) =>
        {
            if (!e.GetCurrentPoint(panel).Properties.IsRightButtonPressed) return;
            last = e.GetPosition(panel);
            e.Pointer.Capture(panel.Navigation);
        };
        panel.Navigation.PointerMoved += (_,e) =>
        {
            if (e.Pointer.Captured != panel.Navigation) return;
            var point = e.GetPosition(panel);
            camera.Navigate(point-last,e.KeyModifiers);
            last = point;
        };
        panel.Navigation.PointerReleased += (_,e) => e.Pointer.Capture(null);
        Calculate();
        await panel.ShowDialog(Owner);
        cameras[0].Focus();
    }
}
