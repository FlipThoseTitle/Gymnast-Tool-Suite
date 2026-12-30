namespace Gymnast_Tool_Suite.Views;

public partial class PreferencesWindow : Window
{
    internal Action<SunDirection>? Preview { get; set; }
    internal int Fps { get; private set; }
    internal SunDirection Direction { get; private set; }
    bool syncing;

    public PreferencesWindow() => InitializeComponent();

    internal PreferencesWindow(int fps, SunDirection direction, string renderer) : this()
    {
        Speed.Text = fps.ToString();
        Device.Text = renderer;
        SetLight(direction);
        Sphere.Changed = SetLight;
        ResetLight.Click += (_, _) => SetLight(default);
        Shadow.TextChanged += (_, _) => ReadLight();
        Heading.TextChanged += (_, _) => ReadLight();
        CancelButton.Click += (_, _) => Close(false);
        ApplyButton.Click += (_, _) =>
        {
            if (!Arithmetic.Integer(Speed.Text, out int rate) || rate is < 1 or > 240)
            {
                Error.Text = "Enter a whole frame rate from 1 to 240.";
                Error.IsVisible = true;
                Speed.Focus();
                return;
            }
            if (!ReadLight())
            {
                Error.Text = "Enter a tilt from 0° to 80° and a heading from 0° to 360°.";
                Error.IsVisible = true;
                return;
            }
            Fps = rate;
            Close(true);
        };
    }

    bool ReadLight()
    {
        if (syncing || !Arithmetic.TryRead(Shadow.Text, out var tilt) || tilt is not (>= 0 and <= 80)
            || !Arithmetic.TryRead(Heading.Text, out var heading) || heading is not (>= 0 and <= 360)) return false;
        if (Direction != new SunDirection(tilt, heading)) SetLight(new(tilt, heading), false);
        return true;
    }

    void SetLight(SunDirection direction) => SetLight(direction, true);

    void SetLight(SunDirection direction, bool updateFields)
    {
        Direction = direction;
        Error.IsVisible = false;
        Sphere.Set(direction);
        if (updateFields)
        {
            syncing = true;
            Shadow.Text = direction.Tilt.ToString();
            Heading.Text = direction.Heading.ToString();
            syncing = false;
        }
        Preview?.Invoke(direction);
    }
}
