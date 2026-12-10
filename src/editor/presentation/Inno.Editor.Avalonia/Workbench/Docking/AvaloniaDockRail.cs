using Avalonia.Controls;
using Dock.Avalonia.Contract;
using Dock.Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaDockRail : StackPanel, IExternalDockSurface
{
    DockControl? IExternalDockSurface.DockControl { get; set; }
    Control IExternalDockSurface.SurfaceControl => this;
}
