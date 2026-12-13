using System;
using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal readonly record struct AvaloniaWorkbenchLayout(
    int width,
    int height,
    double hierarchy,
    double viewport,
    double inspector,
    double bottomFraction,
    bool lightTheme = false,
    string? dockLayout = null,
    WindowState windowState = WindowState.Normal,
    int zoomPercent = AvaloniaEditorZoom.DEFAULT_PERCENT
) {
    internal const string HEADER = "[AvaloniaWorkbench]";

    internal string? previousCenterLayout { get; init; }
    internal string[]? previousClosedPanels { get; init; }
    internal string? previousBottomPanel { get; init; }

    internal string Capture()
        => FormattableString.Invariant($"""
        {HEADER}
        Width={width}
        Height={height}
        Hierarchy={hierarchy:R}
        Viewport={viewport:R}
        Inspector={inspector:R}
        BottomFraction={bottomFraction:R}
        LightTheme={lightTheme}
        DockLayout={dockLayout}
        WindowState={windowState}
        ZoomPercent={zoomPercent}
        """);
}
