using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Gymnast_Tool_Suite.ViewModels;
using Gymnast_Tool_Suite.Views;

namespace Gymnast_Tool_Suite;

/// <summary>
/// Given a view model, returns the corresponding view if possible.
/// </summary>
public class ViewLocator : IDataTemplate
{
    public Control? Build(object? param) => param switch
    {
        MainViewModel => new MainView(),
        null => null,
        _ => new TextBlock { Text = "Not Found: " + param.GetType().FullName }
    };

    public bool Match(object? data)
    {
        return data is ViewModelBase;
    }
}
