using System.Threading.Tasks;

namespace Gymnast_Tool_Suite.Views;

public partial class MainView
{
    static async Task<bool> ResolveImportNames(Window owner, Model destination, Part source)
    {
        var names = new ImportNames(destination, source);
        int count = names.Conflicts.Count;
        if (count == 0) return true;

        Window window = new()
        {
            Title = "Name conflict", Width = 460, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        TextBlock message = new() { TextWrapping = TextWrapping.Wrap };
        TextBox input = new() { MinHeight = 30, FontSize = 14 };
        TextBlock error = new() { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap };
        var auto = Btn("Auto-rename", () =>
        {
            input.Text = names.Suggest();
            input.Focus();
            input.SelectAll();
        });
        var remaining = Btn("Auto-rename remaining", () =>
        {
            while (names.Index < count)
                if (names.Choose(names.Suggest()) is string problem) { error.Text = problem; return; }
            window.Close(true);
        });
        var cancel = Btn("Cancel", () => window.Close(false));
        cancel.IsCancel = true;
        Button confirm = new() { IsDefault = true };
        confirm.Click += (_, _) =>
        {
            if (names.Choose(input.Text?.Trim() ?? "") is string problem)
            {
                error.Text = problem;
                input.Focus();
                return;
            }
            if (names.Index == count) window.Close(true);
            else ShowConflict();
        };
        confirm.Classes.Add("active");

        void ShowConflict()
        {
            window.Title = count == 1 ? "Name conflict" : $"Name conflict {names.Index + 1} of {count}";
            message.Text = $"“{names.Current.Name}” is already in use. Rename the incoming element from {source.Name} before adding it to {destination.Name}.";
            remaining.IsVisible = names.Index + 1 < count;
            confirm.Content = remaining.IsVisible ? "Rename and next" : "Rename and import";
            error.Text = "";
            input.Text = names.Current.Name;
            input.Focus();
            input.SelectAll();
        }

        Grid field = new() { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(auto, 1);
        field.Children.Add(input);
        field.Children.Add(auto);
        window.Content = new StackPanel
        {
            Margin = new(20), Spacing = 10,
            Children =
            {
                message, new TextBlock { Text = "New name" }, field, error,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8, Children = { remaining, cancel, confirm }
                }
            }
        };
        window.Opened += (_, _) => ShowConflict();
        if (!await window.ShowDialog<bool>(owner)) return false;
        names.Apply();
        return true;
    }
}
