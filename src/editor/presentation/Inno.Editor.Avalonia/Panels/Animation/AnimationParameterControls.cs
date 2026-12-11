using System;
using System.Collections.Generic;
using Avalonia.Automation;
using Avalonia.Controls;
using Inno.Animation;

namespace Inno.Editor.Avalonia;

internal static class AnimationParameterControls
{
    internal static Control CreatePreview(
        IReadOnlyList<AnimationParameter> parameters,
        Action<AnimationParameter> change
    ) {
        var rows = new StackPanel { Spacing = 4 };
        foreach (AnimationParameter parameter in parameters)
        {
            rows.Children.Add(AvaloniaInspectorControls.CreatePropertyRow(parameter.name, ValueField(parameter, change)));
        }
        if (parameters.Count == 0)
        {
            rows.Children.Add(new TextBlock { Text = "No parameters", Classes = { "secondary" } });
        }
        var scroll = new ScrollViewer { Content = rows, MaxHeight = 280 };
        return new StackPanel
        {
            MinWidth = 220,
            MaxWidth = 320,
            Children = { AvaloniaInspectorControls.CreateDocumentHeading("Preview values"), scroll }
        };
    }

    internal static (Control content, Func<AnimationParameter[]> read) CreateEditor(
        AnimationParameter[] parameters,
        bool canEdit
    ) {
        var rows = new StackPanel { Spacing = 4 };
        var staged = new List<AnimationParameter>(parameters);
        foreach (AnimationParameter parameter in parameters)
        {
            AddRow(parameter);
        }
        Button? add = null;
        if (canEdit)
        {
            var menu = new MenuFlyout();
            foreach (string kind in new[] { "Bool", "Float" })
            {
                var item = new MenuItem { Header = kind };
                item.Click += (
                    _,
                    _
                ) =>
                {
                    var parameter = new AnimationParameter { name = kind, isFloat = kind == "Float" };
                    staged.Add(parameter);
                    AddRow(parameter);
                };
                menu.Items.Add(item);
            }
            add = new Button { Content = "Add Parameter", Flyout = menu };
        }
        Control section = AvaloniaInspectorControls.CreateDocumentSection("Parameters", rows, add);
        return (section, () => staged.ToArray());

        void AddRow(AnimationParameter parameter)
        {
            Control value = ValueField(parameter, changed =>
            {
                int index = staged.FindIndex(item => item.id == parameter.id);
                if (index >= 0)
                {
                    staged[index] = changed with { name = staged[index].name };
                }
            });
            if (!canEdit)
            {
                value.IsEnabled = false;
                rows.Children.Add(AvaloniaInspectorControls.CreatePropertyRow(parameter.name, value));
                return;
            }

            var name = new TextBox { Text = parameter.name, MinWidth = 0, Classes = { "inspector-input" } };
            AutomationProperties.SetName(name, $"Name of {parameter.name}");
            value.Classes.Add("inspector-input");
            var row = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("2*,3*"),
                ColumnSpacing = 6,
                Children = { name, value }
            };
            Grid.SetColumn(value, 1);
            var remove = new MenuItem { Header = "Delete Parameter" };
            remove.Click += (
                _,
                _
            ) =>
            {
                staged.RemoveAll(item => item.id == parameter.id);
                rows.Children.Remove(row);
            };
            name.ContextMenu = new ContextMenu { Items = { remove } };
            name.TextChanged += (
                _,
                _
            ) =>
            {
                int index = staged.FindIndex(item => item.id == parameter.id);
                if (index >= 0)
                {
                    string text = name.Text?.Trim() is { Length: > 0 } entered ? entered : parameter.name;
                    staged[index] = staged[index] with { name = text };
                }
            };
            rows.Children.Add(row);
        }
    }

    private static Control ValueField(
        AnimationParameter parameter,
        Action<AnimationParameter> change
    ) {
        if (parameter.isFloat)
        {
            var number = new NumericUpDown
            {
                Value = (decimal)Math.Clamp((double)parameter.defaultFloat, -1e27, 1e27),
                Increment = 0.1m,
                MinWidth = 80
            };
            AutomationProperties.SetName(number, parameter.name);
            number.ValueChanged += (
                _,
                _
            ) =>
            {
                if (number.Value is { } value)
                {
                    change(parameter with { defaultFloat = (float)value });
                }
            };
            return number;
        }
        var toggle = new CheckBox { IsChecked = parameter.defaultBool };
        AutomationProperties.SetName(toggle, parameter.name);
        toggle.IsCheckedChanged += (
            _,
            _
        ) => change(parameter with { defaultBool = toggle.IsChecked == true });
        return toggle;
    }
}
