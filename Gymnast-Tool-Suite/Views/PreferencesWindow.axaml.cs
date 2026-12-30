namespace Gymnast_Tool_Suite.Views;

public partial class PreferencesWindow : Window
{
    internal Action<double>? Preview { get; set; }
    internal int Fps => (int)Speed.Value!.Value;
    internal double Angle => (double)Shadow.Value!.Value;

    public PreferencesWindow() => InitializeComponent();

    internal PreferencesWindow(int fps, double angle, string renderer) : this()
    {
        Speed.Value = fps;
        Shadow.Value = (decimal)angle;
        Device.Text = renderer;
        Shadow.ValueChanged += (_, _) =>
        {
            if (Shadow.Value is >= -80 and <= 80) Preview?.Invoke(Angle);
        };
        CancelButton.Click += (_, _) => Close(false);
        ApplyButton.Click += (_, _) =>
        {
            if (Speed.Value is not (>= 1 and <= 240) || Speed.Value != Fps) { Speed.Focus(); return; }
            if (Shadow.Value is not (>= -80 and <= 80)) { Shadow.Focus(); return; }
            Close(true);
        };
    }
}
