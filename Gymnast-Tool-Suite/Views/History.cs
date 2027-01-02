namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    // A selection step keeps only identifiers. Scene edits also carry the scene
    // snapshot so restored selections can resolve against recreated objects.
    internal sealed record SelectionState(int ModelIndex, int SourceIndex, bool WholeModel,
        string[] Elements, int[] Sources, (int Source, string Section)[] Sections, string? Joint, string? ModelFilter);

    sealed record HistoryEntry(string? Data, SelectionState Selection);
    readonly Stack<HistoryEntry> undo = new(), redo = new();

    internal SelectionState CaptureSelection() => new(
        scene.Models.IndexOf(model), model.Parts.IndexOf(part), modelSelected,
        selected.Select(e => e.Name).ToArray(), selectedSources.Select(p => model.Parts.IndexOf(p)).ToArray(),
        selectedSections.Select(s => (model.Parts.IndexOf(s.Source), s.Section)).ToArray(), joint?.Name, ModellingMode ? filter : null);

    internal void RememberSelection(SelectionState before)
    {
        if (before.ModelIndex == scene.Models.IndexOf(model) && before.SourceIndex == model.Parts.IndexOf(part)
            && before.WholeModel == modelSelected && before.Joint == joint?.Name
            && before.Elements.SequenceEqual(selected.Select(e => e.Name))
            && before.Sources.SequenceEqual(selectedSources.Select(p => model.Parts.IndexOf(p)))
            && before.Sections.SequenceEqual(selectedSections.Select(s => (model.Parts.IndexOf(s.Source), s.Section))))
            return;
        PushUndo(null, before);
    }

    internal void Record()
    {
        Stop();
        InvalidateAuto();
        PushUndo(scene.Save(), CaptureSelection());
    }

    void PushUndo(string? data, SelectionState state)
    {
        undo.Push(new(data, state));
        redo.Clear();
        if (undo.Count <= 60) return;
        var recent = undo.Take(50).Reverse().ToArray();
        undo.Clear();
        foreach (var entry in recent) undo.Push(entry);
    }

    void NavigateHistory(bool back)
    {
        Stop();
        if (!(back ? undo : redo).TryPop(out var entry)) return;
        (back ? redo : undo).Push(new(entry.Data == null ? null : scene.Save(), CaptureSelection()));
        if (entry.Data != null)
        {
            var restored = SceneData.FromSnapshot(entry.Data);
            // History recreates the scene. Rebind the lock independently of selection.
            if (followTarget is { } target &&
                restored.Models.FirstOrDefault(m => m.Name == target.owner.Name) is { } owner &&
                owner.Index().TryGetValue(target.item.Name, out var item))
                followTarget = (owner, item);
            if (lockedModel != null)
            {
                var trailOwner = restored.Models.FirstOrDefault(m => m.Name == lockedModel.Name);
                var names = lockedNodes.Select(n => n.Name).ToHashSet();
                SetTrailLock(trailOwner,trailOwner?.Items.Where(n => names.Contains(n.Name)).ToArray() ?? []);
            }
            Restore(restored);
        }

        RestoreSelection(entry.Selection);
        RefreshPanels(false);
    }

    void RestoreSelection(SelectionState state)
    {
        if (ModellingMode && state.ModelFilter != null) filter = state.ModelFilter;
        model = scene.Models[state.ModelIndex];
        part = model.Parts[state.SourceIndex];
        modelSelected = state.WholeModel;
        var items = model.Index();
        selected.Clear();
        foreach (var name in state.Elements)
            if (items.TryGetValue(name, out var item)) selected.Add(item);
        selectedSources.Clear();
        foreach (int i in state.Sources) selectedSources.Add(model.Parts[i]);
        selectedSections.Clear();
        foreach (var (i, section) in state.Sections) selectedSections.Add((model.Parts[i], section));
        joint = state.Joint == null ? null : items.GetValueOrDefault(state.Joint);
        chain.Clear();
        rangeAnchor = selectedSections.Count != 0 ? selectedSections.Last()
            : selectedSources.Count != 0 ? selectedSources.Last() : selected.LastOrDefault();
    }
}
