namespace Gymnast_Tool_Suite.Views;

public partial class PreferencesWindow : Window
{
    internal Action<SunDirection>? Preview { get; set; }
    internal int Fps { get; private set; }
    internal SunDirection Direction { get; private set; }
    bool syncing;

    internal ImportSettings AnimationImport => new((ImportMode)ModePicker.SelectedIndex,
        AccuracyPicker.SelectedIndex switch { 0 => 10, 2 => 20, _ => 15 });

    public PreferencesWindow()
    {
        InitializeComponent();
        Hints.Set(Speed,"Scene frame rate","Enter 1 to 240 frames per second. Higher values play the same frames faster.");
        Hints.Set(ModePicker,"Choose how to import motion",
            "Original adds a key on every frame.\nUnbake keeps individually edited frames and adds keyframes where needed to match the motion.\nFull Unbake rebuilds all motion with editable Bézier curves.");
        Hints.Set(AccuracyPicker,"Import accuracy","Use a smaller distance to follow the original motion more closely. This may add more keyframes. Original mode keeps every frame.");
        ToolTip.SetShowOnDisabled(AccuracyPicker,true);
        Hints.Set(Sphere,"Aim the light","Drag the dot to move the light. This is a view from above. Right is +X and up is +Z.");
        Hints.Set(Shadow,"Light tilt","Enter 0 for overhead light. Increase the tilt up to 80 degrees for longer shadows.");
        Hints.Set(Heading,"Light direction","Turn the light around the scene. Use 0° for right (+X) or 90° for up (+Z) in the diagram.");
        Hints.Set(ResetLight,"Reset the light","Move the light directly overhead.");
        ModePicker.SelectionChanged += (_,_) => AccuracyPicker.IsEnabled = ModePicker.SelectedIndex != 0;
    }

    internal PreferencesWindow(int fps, SunDirection direction, string renderer, ImportSettings? import = null) : this()
    {
        import ??= new();
        ModePicker.SelectedIndex = (int)import.Mode;
        AccuracyPicker.SelectedIndex = import.Tolerance switch { 10 => 0, 20 => 2, _ => 1 };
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
