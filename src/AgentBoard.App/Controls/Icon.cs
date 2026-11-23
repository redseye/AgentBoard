using Avalonia;
using Avalonia.Controls.Primitives;
using Avalonia.Media;

namespace AgentBoard.App.Controls;

/// <summary>
/// A line icon: a geometry on a 24x24 grid drawn as a round stroke in the inherited Foreground, so it follows the
/// text colour of whatever contains it (buttons, navigation items) in both themes. Its look is the ControlTheme in
/// Styles\Controls.axaml.
/// </summary>
public class Icon : TemplatedControl
{
    public static readonly StyledProperty<Geometry?> DataProperty = AvaloniaProperty.Register<Icon, Geometry?>(nameof(Data));

    public static readonly StyledProperty<double> StrokeThicknessProperty = AvaloniaProperty.Register<Icon, double>(nameof(StrokeThickness), 2.0);

    public Geometry? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public double StrokeThickness
    {
        get => GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }
}
