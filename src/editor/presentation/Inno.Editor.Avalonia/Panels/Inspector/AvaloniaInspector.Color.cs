using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private const string COLOR_CONTRACT = "Inno.Core.Mathematics/Inno.Core.Mathematics.Color";
    private const string COLOR_HISTORY = "InspectorColors";
    private const int RECENT_COUNT = 10;
    private Flyout? m_colorFlyout;

    private Control CreateInspectorColor(
        string label,
        Color initial,
        bool mixed,
        Action<JsonObject>? commit,
        Func<JsonObject, EditorActionRequest>? createRequest = null,
        PropertyField? binding = null
    ) {
        var swatch = new InspectorColorSurface(InspectorColorSurfaceKind.Preview) { Width = 17, Height = 15 };
        TextBlock colorValue = InspectorLabel(string.Empty);
        var preview = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 6 };
        swatch.IsVisible = !mixed;
        swatch.SetColor(initial.ToHsv());
        AddInspectorCell(preview, swatch, 0);
        AddInspectorCell(preview, colorValue, 1);
        colorValue.Text = mixed ? MIXED_VALUE : InspectorColorPicker.Hex(initial);
        if (commit is null && createRequest is null)
        {
            if (binding is not null)
            {
                binding.update = (
                    next,
                    different,
                    _
                ) =>
                {
                    if (TryReadInspectorColor(next, out Color color))
                    {
                        swatch.IsVisible = !different;
                        swatch.SetColor(color.ToHsv());
                        colorValue.Text = different ? MIXED_VALUE : InspectorColorPicker.Hex(color);
                    }
                };
            }
            return preview;
        }

        var flyout = new Flyout { FlyoutPresenterClasses = { "inspector-color-popup" } };
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = preview,
            Flyout = flyout
        };
        AutomationProperties.SetName(button, label);
        bool accept = false;
        Color? selected = null;
        Color? pendingColor = null;
        flyout.Opening += (
            _,
            _
        ) =>
        {
            m_colorFlyout = flyout;
            accept = false;
            selected = null;
            var picker = new InspectorColorPicker(initial, ReadRecentColors(), Preview);
            flyout.Content = picker;
            AutomationProperties.SetName(picker, $"Pick {label}");
            picker.AddHandler(InputElement.KeyDownEvent, OnPickerKey, RoutingStrategies.Bubble, handledEventsToo: true);
        };
        flyout.Opened += (
            _,
            _
        ) => (flyout.Content as InspectorColorPicker)?.Focus();
        flyout.Closed += (
            _,
            _
        ) =>
        {
            m_colorFlyout = null;
            flyout.Content = null;
            Color? result = selected;
            bool commitColor = accept && result is { } next && (mixed || next != initial);
            m_enqueue(() =>
            {
                FinishInspectorEdit(cancel: !commitColor);
                if (commitColor && result is { } chosen)
                {
                    commit?.Invoke(EncodeColor(chosen));
                    RememberColor(chosen);
                }
                m_requestRefresh();
            });
            swatch.IsVisible = !mixed;
            swatch.SetColor(initial.ToHsv());
            colorValue.Text = mixed ? MIXED_VALUE : InspectorColorPicker.Hex(initial);
        };
        button.DetachedFromVisualTree += (
            _,
            _
        ) => flyout.Hide();
        return button;

        void Preview(Color next)
        {
            if (m_colorFlyout != flyout)
            {
                return;
            }
            selected = next;
            swatch.IsVisible = true;
            swatch.SetColor(next.ToHsv());
            colorValue.Text = InspectorColorPicker.Hex(next);
            if (createRequest is null)
            {
                return;
            }
            bool queued = pendingColor.HasValue;
            pendingColor = next;
            if (queued)
            {
                return;
            }
            m_enqueue(() =>
            {
                Color latest = pendingColor!.Value;
                pendingColor = null;
                try
                {
                    EditorActionRequest request = createRequest(EncodeColor(latest));
                    if (m_inspectorGesture is null)
                    {
                        EditorActionAvailability availability = m_interactions.Query(request);
                        if (!availability.canExecute)
                        {
                            m_reportStatus(availability.reason);
                            flyout.Hide();
                            return;
                        }
                        m_inspectorGesture = new EditorEditGesture(m_interactions, $"Change {label}");
                    }
                    EditorActionResult result = m_inspectorGesture.Execute(request);
                    if (!result.succeeded)
                    {
                        m_reportStatus(result.message);
                        flyout.Hide();
                    }
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException)
                {
                    m_reportStatus(error.Message);
                    flyout.Hide();
                }
            });
        }

        void OnPickerKey(
            object? sender,
            KeyEventArgs args
        ) {
            if (args.Key is not (Key.Enter or Key.Escape) || sender is not InspectorColorPicker picker || picker.isModeOpen)
            {
                return;
            }
            args.Handled = true;
            accept = args.Key == Key.Enter && picker.AcceptText();
            if (args.Key == Key.Escape || accept)
            {
                flyout.Hide();
            }
        }
    }

    private Color[] ReadRecentColors()
    {
        if (!m_context.TryGetLayoutSection(COLOR_HISTORY, out IReadOnlyDictionary<string, string> values)
            || !values.TryGetValue("Recent", out string? encoded)
        ) {
            return [];
        }
        var colors = new List<Color>(RECENT_COUNT);
        foreach (string token in encoded.Split(',').Take(RECENT_COUNT))
        {
            if (InspectorColorPicker.TryParseHex(token, 255, out Color color))
            {
                colors.Add(color);
            }
        }
        return colors.ToArray();
    }

    private void RememberColor(Color color)
    {
        IEnumerable<Color> colors = ReadRecentColors().Prepend(color).Distinct().Take(RECENT_COUNT);
        string recent = string.Join(",", colors.Select(InspectorColorPicker.Hex));
        m_context.SetLayoutSection(COLOR_HISTORY, [new KeyValuePair<string, string>("Recent", recent)]);
    }

    private static JsonObject EncodeColor(Color color)
        => new()
    {
        ["r"] = color.R / 255f,
        ["g"] = color.G / 255f,
        ["b"] = color.B / 255f,
        ["a"] = color.A / 255f
    };

    private static bool TryReadInspectorColor(
        JsonElement value,
        out Color color
    ) {
        if (value.ValueKind == JsonValueKind.Object
            && TryReadColorChannel(value, "r", out byte red)
            && TryReadColorChannel(value, "g", out byte green)
            && TryReadColorChannel(value, "b", out byte blue)
            && TryReadColorChannel(value, "a", out byte alpha)
        ) {
            color = Color.FromArgb(alpha, red, green, blue);
            return true;
        }
        color = default;
        return false;
    }

    private static bool TryReadColorChannel(
        JsonElement value,
        string name,
        out byte channel
    ) {
        if (value.TryGetProperty(name, out JsonElement encoded) && encoded.ValueKind == JsonValueKind.Number
            && encoded.TryGetSingle(out float number) && float.IsFinite(number)
        ) {
            channel = (byte)MathF.Round(Math.Clamp(number, 0f, 1f) * 255f);
            return true;
        }
        channel = 0;
        return false;
    }
}
