using CommunityToolkit.Mvvm.ComponentModel;

namespace Gymnast_Tool_Suite.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    [ObservableProperty]
    public partial string Greeting { get; set; } = "Welcome to Avalonia!";
}
