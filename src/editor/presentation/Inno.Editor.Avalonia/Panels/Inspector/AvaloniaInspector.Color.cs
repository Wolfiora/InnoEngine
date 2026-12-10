using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private const string COLOR_CONTRACT = "Inno.Core.Mathematics/Inno.Core.Mathematics.Color";

    private static Control CreateInspectorColor(
        string label,
        Color initial,
        bool mixed,
        Action<JsonObject>? commit
    ) {
        var swatch = new Border { Height = 16, CornerRadius = new CornerRadius(2) };
        TextBlock colorValue = InspectorLabel(string.Empty);
        var preview = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        AddInspectorCell(preview, swatch, 0);
        AddInspectorCell(preview, colorValue, 1);
        swatch.Background = mixed ? null : new SolidColorBrush(initial);
        colorValue.Text = mixed ? MIXED_VALUE : $"#{initial.R:X2}{initial.G:X2}{initial.B:X2}{initial.A:X2}";
        if (commit is null)
        {
            return preview;
        }

        var picker = new ColorView { Color = initial, IsAlphaEnabled = true, IsAlphaVisible = true };
        var apply = new Button { Classes = { "accent" }, Content = "Apply", IsEnabled = mixed };
        var cancel = new Button { Content = "Cancel" };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 6,
            Children = { cancel, apply }
        };
        var flyout = new Flyout { Content = new StackPanel { Width = 300, Spacing = 8, Children = { picker, buttons } } };
        var button = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = preview,
            Flyout = flyout
        };
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetName(picker, $"Pick {label}");
        flyout.Opening += (
            _,
            _
        ) =>
        {
            picker.Color = initial;
            apply.IsEnabled = mixed;
        };
        picker.ColorChanged += (
            _,
            _
        ) => apply.IsEnabled = mixed || picker.Color != initial;
        cancel.Click += (
            _,
            _
        ) => flyout.Hide();
        apply.Click += (
            _,
            _
        ) =>
        {
            Color selected = picker.Color;
            flyout.Hide();
            if (mixed || selected != initial)
            {
                commit(new JsonObject
                {
                    ["r"] = selected.R / 255f,
                    ["g"] = selected.G / 255f,
                    ["b"] = selected.B / 255f,
                    ["a"] = selected.A / 255f
                });
            }
        };
        return button;
    }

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
