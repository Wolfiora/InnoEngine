using System;
using System.Globalization;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private sealed class ScrubbableNumberInput(
        EditorActionValueKind kind,
        double? lowerBound,
        double? upperBound
    ) : TextBox
    {
        /// <inheritdoc/>
        protected override Type StyleKeyOverride => typeof(TextBox);

        internal bool isScrubbing { get; private set; }

        internal Action<bool>? finishScrub { get; set; }

        internal void ConfigureLabel(TextBlock label)
        {
            string? initialText = null;
            bool integer = kind == EditorActionValueKind.Integer;
            decimal minimum = lowerBound is double lower && lower > (double)decimal.MinValue
                              ? (decimal)lower
                              : decimal.MinValue;
            decimal maximum = upperBound is double upper && upper < (double)decimal.MaxValue
                              ? (decimal)upper
                              : decimal.MaxValue;
            AvaloniaInspectorControls.BindNumericLabel(
                label,
                () =>
                {
                    initialText = Text;
                    return !IsReadOnly && IsEnabled
                           && decimal.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal value)
                           ? value
                           : null;
                },
                (
                    initial,
                    distance
                ) =>
                {
                    decimal offset = integer ? decimal.Truncate((decimal)distance) : (decimal)distance * 0.01m;
                    decimal value = AvaloniaInspectorControls.ClampNumericOffset(initial, offset, minimum, maximum);
                    string? next = value == initial ? initialText : value.ToString("G29", CultureInfo.InvariantCulture);
                    if (!string.Equals(Text, next, StringComparison.Ordinal))
                    {
                        isScrubbing = true;
                        Text = next;
                    }
                },
                cancel =>
                {
                    finishScrub?.Invoke(cancel);
                    isScrubbing = false;
                }
            );
        }
    }
}
