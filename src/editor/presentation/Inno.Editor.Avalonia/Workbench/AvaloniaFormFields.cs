using System;
using System.Collections.Generic;
using Avalonia.Controls;

namespace Inno.Editor.Avalonia;

internal static class AvaloniaFormFields
{
    internal static TextBox Text(
        string value,
        Action<string> update
    ) {
        var input = new TextBox { Text = value };
        input.TextChanged += (
            _,
            _
        ) => update(input.Text ?? string.Empty);
        return input;
    }

    internal static NumericUpDown PositiveInt(
        int value,
        Action<int> update
    ) {
        var input = new NumericUpDown
        {
            Minimum = 1,
            Maximum = int.MaxValue,
            Value = value,
            Increment = 1,
            FormatString = "0"
        };
        input.ValueChanged += (
            _,
            args
        ) =>
        {
            if (args.NewValue is { } number)
            {
                update(decimal.ToInt32(number));
            }
        };
        return input;
    }

    internal static CheckBox Check(
        bool value,
        Action<bool> update
    ) {
        var input = new CheckBox { IsChecked = value };
        input.IsCheckedChanged += (
            _,
            _
        ) => update(input.IsChecked == true);
        return input;
    }

    internal static ComboBox Select<T>(
        IReadOnlyList<T> values,
        T selected,
        Func<T, string> label,
        Action<T> update
    ) {
        int index = -1;
        var labels = new string[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            labels[i] = label(values[i]);
            if (EqualityComparer<T>.Default.Equals(values[i], selected))
            {
                index = i;
            }
        }
        var input = new ComboBox { ItemsSource = labels, SelectedIndex = index };
        input.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (input.SelectedIndex >= 0)
            {
                update(values[input.SelectedIndex]);
            }
        };
        return input;
    }
}
