using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Editor.Assets;

namespace Inno.Editor.Avalonia;

internal sealed class AvaloniaFormFields(Func<DragEventArgs, Guid?> resolveDrag)
{
    internal ComboBox SelectAssetReference(
        string label,
        string? token,
        Func<IReadOnlyList<AssetReferenceChoice>> readChoices,
        Action<string?> update
    ) {
        var input = new ComboBox { PlaceholderText = "Unavailable" };
        IReadOnlyList<AssetReferenceChoice> choices = readChoices();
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
        BindAssetDrop(input, FindChoice, RefreshChoices);
        return input;

        void RefreshChoices()
        {
            IReadOnlyList<AssetReferenceChoice> current = readChoices();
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
                labels[index + 1] = choices[index].label;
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

        int FindChoice(Guid id)
        {
            for (int index = 0; index < choices.Count; index++)
            {
                if (choices[index].persistentID == id)
                {
                    return index + 1;
                }
            }
            return -1;
        }
    }

    internal void BindAssetDrop(
        ComboBox input,
        Func<Guid, int> findChoice,
        Action refresh
    ) {
        DragDrop.SetAllowDrop(input, true);
        DragDrop.AddDragEnterHandler(input, (
            _,
            _
        ) => refresh());
        DragDrop.AddDragOverHandler(input, (
            _,
            args
        ) => Resolve(args));
        DragDrop.AddDropHandler(input, (
            _,
            args
        ) =>
        {
            refresh();
            int index = Resolve(args);
            if (index >= 0)
            {
                // Follow the same validation and edit path as a choice made from the dropdown.
                input.SelectedIndex = index;
            }
        });

        int Resolve(DragEventArgs args)
        {
            int index = input.IsEffectivelyEnabled && resolveDrag(args) is { } id && id != Guid.Empty
                        ? findChoice(id)
                        : -1;
            args.DragEffects = index >= 0 ? DragDropEffects.Copy : DragDropEffects.None;
            args.Handled = true;
            return index;
        }
    }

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
