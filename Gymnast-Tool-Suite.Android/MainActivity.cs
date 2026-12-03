using Android.App;
using Android.Content.PM;
using Avalonia;
using Avalonia.Android;

namespace Gymnast_Tool_Suite.Android;

[Activity(
    Label = "Gymnast_Tool_Suite.Android",
    Theme = "@style/MyTheme.NoActionBar",
    Icon = "@drawable/icon",
    MainLauncher = true,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
}
