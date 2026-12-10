using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private sealed class ScrubbableNumberInput(
        EditorActionValueKind kind,
        InspectionPropertyState property,
        Action<Action> enqueue,
        Action<TextBox, bool> complete
    ) : TextBox
    {
        /// <inheritdoc/>
        protected override Type StyleKeyOverride => typeof(TextBox);

        internal void ConfigureLabel(TextBlock label)
        {
            label.Cursor = new Cursor(StandardCursorType.SizeWestEast);
            IPointer? pointer = null;
            double startX = 0;
            double distance = 0;
            decimal firstValue = 0;
            string? initialText = null;
            label.PointerPressed += (
                _,
                args
            ) =>
            {
                if (pointer is not null || IsReadOnly || !IsEnabled
                    || !args.GetCurrentPoint(label).Properties.IsLeftButtonPressed
                    || !decimal.TryParse(Text, NumberStyles.Float, CultureInfo.InvariantCulture, out firstValue)
                ) {
                    return;
                }
                startX = args.GetPosition(label).X;
                distance = 0;
                initialText = Text;
                pointer = args.Pointer;
                pointer.Capture(label);
                args.Handled = true;
            };
            label.PointerMoved += (
                _,
                args
            ) =>
            {
                if (pointer != args.Pointer)
                {
                    return;
                }
                double x = args.GetPosition(label).X;
                distance += (x - startX) * (args.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 0.1 : 1);
                startX = x;
                decimal delta = (decimal)distance * (kind == EditorActionValueKind.Integer ? 1m : 0.01m);
                if (kind == EditorActionValueKind.Integer)
                {
                    delta = decimal.Truncate(delta);
                }
                decimal min = property.minimum is double lower && lower > (double)decimal.MinValue
                              ? (decimal)lower
                              : decimal.MinValue;
                decimal max = property.maximum is double upper && upper < (double)decimal.MaxValue
                              ? (decimal)upper
                              : decimal.MaxValue;
                decimal value;
                try
                {
                    value = Math.Clamp(firstValue + delta, min, max);
                }
                catch (OverflowException)
                {
                    value = delta > 0 ? max : min;
                }
                string? next = value == firstValue ? initialText : value.ToString("G29", CultureInfo.InvariantCulture);
                if (!string.Equals(Text, next, StringComparison.Ordinal))
                {
                    Text = next;
                }
                args.Handled = true;
            };
            label.PointerReleased += (
                _,
                args
            ) =>
            {
                if (pointer == args.Pointer)
                {
                    pointer.Capture(null);
                    args.Handled = true;
                }
            };
            label.PointerCaptureLost += (
                _,
                _
            ) =>
            {
                pointer = null;
                enqueue(() => complete(this, false));
            };
        }
    }
}
