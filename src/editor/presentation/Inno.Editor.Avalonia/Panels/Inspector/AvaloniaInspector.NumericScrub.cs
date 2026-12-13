using System;
using System.Globalization;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    internal sealed class ScrubbableNumberInput(
        AvaloniaInspectorControls controls,
        EditorActionValueKind kind,
        double? lowerBound,
        double? upperBound,
        Action<Action> enqueue,
        Action<TextBox, bool> complete
    ) : TextBox
    {
        /// <inheritdoc/>
        protected override Type StyleKeyOverride => typeof(TextBox);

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
            controls.BindNumericLabel(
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
                    decimal value = controls.ClampNumericOffset(initial, offset, minimum, maximum);
                    string? next = value == initial ? initialText : value.ToString("G29", CultureInfo.InvariantCulture);
                    if (!string.Equals(Text, next, StringComparison.Ordinal))
                    {
                        Text = next;
                    }
                },
                () => enqueue(() => complete(this, false))
            );
        }
    }
}
