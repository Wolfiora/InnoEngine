using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Assets;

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

    internal static ComboBox SelectAssetReference(
        string label,
        string? token,
        Func<IReadOnlyList<(AssetPath path, string token)>> readChoices,
        Func<DragEventArgs, AssetPath?> resolveDrag,
        Action<string?> update
    ) {
        var input = new ComboBox { PlaceholderText = "Unavailable" };
        IReadOnlyList<(AssetPath path, string token)> choices = readChoices();
        bool refreshing = false;
        ShowChoices();
        AutomationProperties.SetName(input, label);
        input.DropDownOpened += (
            _,
            _
        ) => RefreshChoices();
        input.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (refreshing || input.SelectedIndex < 0)
            {
                return;
            }
            string? selected = input.SelectedIndex == 0 ? null : choices[input.SelectedIndex - 1].token;
            if (selected is not null && !readChoices().Any(choice => choice.token == selected))
            {
                RefreshChoices();
                return;
            }
            Commit(selected);
        };
        DragDrop.SetAllowDrop(input, true);
        DragDrop.AddDragEnterHandler(input, (
            _,
            _
        ) => RefreshChoices());
        DragDrop.AddDragOverHandler(input, (
            _,
            args
        ) =>
        {
            args.DragEffects = FindDraggedToken(args) is not null ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        });
        DragDrop.AddDropHandler(input, (
            _,
            args
        ) =>
        {
            choices = readChoices();
            string? dropped = FindDraggedToken(args);
            if (dropped is not null)
            {
                Commit(dropped);
            }
            ShowChoices();
            args.DragEffects = dropped is not null ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
        });
        return input;

        void RefreshChoices()
        {
            IReadOnlyList<(AssetPath path, string token)> current = readChoices();
            if (!choices.SequenceEqual(current))
            {
                choices = current;
                ShowChoices();
            }
        }

        void ShowChoices()
        {
            var labels = new string[choices.Count + 1];
            labels[0] = "None";
            int selected = token is null ? 0 : -1;
            for (int index = 0; index < choices.Count; index++)
            {
                labels[index + 1] = choices[index].path.ToString();
                if (choices[index].token == token)
                {
                    selected = index + 1;
                }
            }
            refreshing = true;
            input.ItemsSource = labels;
            input.SelectedIndex = selected;
            refreshing = false;
        }

        void Commit(string? selected)
        {
            if (selected != token)
            {
                token = selected;
                update(selected);
            }
        }

        string? FindDraggedToken(DragEventArgs args)
        {
            AssetPath? dropped = resolveDrag(args);
            return choices.FirstOrDefault(choice => choice.path == dropped).token;
        }
    }
}
