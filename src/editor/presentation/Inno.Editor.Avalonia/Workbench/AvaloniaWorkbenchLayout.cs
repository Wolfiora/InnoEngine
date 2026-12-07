using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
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
    WindowState windowState = WindowState.Normal
) {
    private const string C_HEADER = "[AvaloniaWorkbench]";
    private const string C_SINGLE_DOCK_HEADER = "[Avalonia]";

    internal string? previousCenterLayout { get; init; }
    internal string[]? previousClosedPanels { get; init; }
    internal string? previousBottomPanel { get; init; }

    internal string Capture()
        => FormattableString.Invariant($"""
        {C_HEADER}
        Width={width}
        Height={height}
        Hierarchy={hierarchy:R}
        Viewport={viewport:R}
        Inspector={inspector:R}
        BottomFraction={bottomFraction:R}
        LightTheme={lightTheme}
        DockLayout={dockLayout}
        WindowState={windowState}
        """);

    internal static AvaloniaWorkbenchLayout? Read(string? document)
    {
        if (string.IsNullOrEmpty(document))
        {
            return null;
        }
        using var reader = new StringReader(document);
        string? header = reader.ReadLine();
        if (header is not (C_HEADER or C_SINGLE_DOCK_HEADER))
        {
            return null;
        }
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.ReadLine() is { Length: > 0 } line)
        {
            int separator = line.IndexOf('=');
            if (separator <= 0 || !values.TryAdd(line[..separator], line[(separator + 1)..]))
            {
                throw new FormatException("The Avalonia Editor layout contains an invalid entry.");
            }
        }
        return new AvaloniaWorkbenchLayout(
            ReadDimension("Width"),
            ReadDimension("Height"),
            ReadWeight("Hierarchy"),
            ReadWeight("Viewport"),
            ReadWeight("Inspector"),
            values.ContainsKey("BottomFraction") ? ReadFraction("BottomFraction") : 0.25,
            values.ContainsKey("LightTheme") && ReadVisibility("LightTheme"),
            values.GetValueOrDefault("DockLayout"),
            values.GetValueOrDefault("WindowState") switch
            {
                nameof(WindowState.Maximized) => WindowState.Maximized,
                nameof(WindowState.FullScreen) => WindowState.FullScreen,
                _ => WindowState.Normal
            }
        )
        {
            previousCenterLayout = values.GetValueOrDefault("ViewportDockLayout"),
            previousClosedPanels = header == C_SINGLE_DOCK_HEADER ? ReadPreviousClosedPanels() : null,
            previousBottomPanel = header == C_SINGLE_DOCK_HEADER ? ReadPreviousBottomPanel() : null
        };

        string[] ReadPreviousClosedPanels()
        {
            List<string> closed = [];
            if (values.ContainsKey("HierarchyVisible") && !ReadVisibility("HierarchyVisible"))
            {
                closed.Add(AvaloniaStandardPanel.C_HIERARCHY);
            }
            if (values.ContainsKey("InspectorVisible") && !ReadVisibility("InspectorVisible"))
            {
                closed.Add(AvaloniaStandardPanel.C_INSPECTOR);
            }
            return closed.ToArray();
        }

        string? ReadPreviousBottomPanel()
            => values.GetValueOrDefault("BottomTab") switch
        {
            "Console" => AvaloniaStandardPanel.C_CONSOLE,
            "Stats" => AvaloniaStandardPanel.C_STATS,
            _ => null
        };

        int ReadDimension(string key)
            => int.TryParse(values.GetValueOrDefault(key), NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0
               ? value
               : throw new FormatException($"The Avalonia Editor layout has an invalid '{key}' dimension.");

        double ReadWeight(string key)
            => double.TryParse(values.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
               && double.IsFinite(value) && value > 0
               ? value
               : throw new FormatException($"The Avalonia Editor layout has an invalid '{key}' column weight.");

        double ReadFraction(string key)
            => double.TryParse(values.GetValueOrDefault(key), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
               && value is > 0 and < 1
               ? value
               : throw new FormatException($"The Avalonia Editor layout has an invalid '{key}' fraction.");

        bool ReadVisibility(string key)
            => bool.TryParse(values.GetValueOrDefault(key), out bool value)
               ? value
               : throw new FormatException($"The Avalonia Editor layout has an invalid '{key}' visibility.");
    }
}
