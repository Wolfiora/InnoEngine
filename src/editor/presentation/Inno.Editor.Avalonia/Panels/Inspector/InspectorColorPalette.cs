using Avalonia;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed class InspectorColorPalette
{
    internal readonly IPen border = new Pen(new SolidColorBrush(Color.FromRgb(91, 94, 101)));
    internal readonly IPen handleEdge = new Pen(Brushes.Black, 3);
    internal readonly IPen handle = new Pen(Brushes.White);
    internal readonly RelativePoint top = new(0, 0, RelativeUnit.Relative);
    internal readonly RelativePoint right = new(1, 0, RelativeUnit.Relative);
    internal readonly RelativePoint bottom = new(0, 1, RelativeUnit.Relative);
    internal readonly IBrush checkLight = new SolidColorBrush(Color.FromRgb(140, 140, 140));
    internal readonly IBrush checkDark = new SolidColorBrush(Color.FromRgb(95, 95, 95));

    internal readonly LinearGradientBrush hue = new()
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops =
        [
            new GradientStop(Colors.Red, 0),
            new GradientStop(Colors.Yellow, 1d / 6),
            new GradientStop(Colors.Lime, 2d / 6),
            new GradientStop(Colors.Cyan, 3d / 6),
            new GradientStop(Colors.Blue, 4d / 6),
            new GradientStop(Colors.Magenta, 5d / 6),
            new GradientStop(Colors.Red, 1)
        ]
    };
}
