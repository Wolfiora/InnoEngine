using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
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
        var staged = new List<AnimationParameter>(parameters);
        var lists = new StackPanel { Classes = { "inspector-fields" }, Children = { CreateList(false), CreateList(true) } };
        Control section = AvaloniaInspectorControls.CreateInspectorSection("Parameters", lists);
        return (section, () => staged.ToArray());

        Control CreateList(bool isFloat)
        {
            string title = isFloat ? "Float" : "Bool";
            var list = new InspectorListEditor<AnimationParameter>(
                "Items",
                parameters.Where(parameter => parameter.isFloat == isFloat),
                DrawParameter,
                _ => new AnimationParameter { name = title, isFloat = isFloat },
                values =>
                {
                    int next = 0;
                    for (int index = 0; index < staged.Count; index++)
                    {
                        if (staged[index].isFloat != isFloat)
                        {
                            continue;
                        }
                        if (next < values.Count)
                        {
                            staged[index] = values[next++];
                        }
                        else
                        {
                            staged.RemoveAt(index--);
                        }
                    }
                    staged.AddRange(values.Skip(next));
                },
                canEdit
            );
            AutomationProperties.SetName(list, $"{title} items");
            return AvaloniaInspectorControls.CreatePropertyRow(
                title,
                list,
                configureLabel: label => label.VerticalAlignment = VerticalAlignment.Top
            );
        }
    }

    private static Control DrawParameter(
        string label,
        AnimationParameter parameter,
        Action<AnimationParameter> change
    ) {
        AnimationParameter current = parameter;
        var name = new TextBox { Text = current.name, MinWidth = 0, Classes = { "inspector-input" } };
        AutomationProperties.SetName(name, $"{label} name");
        name.TextChanged += (
            _,
            _
        ) =>
        {
            string text = name.Text?.Trim() is { Length: > 0 } entered ? entered : parameter.name;
            current = current with { name = text };
            change(current);
        };
        Control value = ValueField(parameter, changed =>
        {
            current = changed with { name = current.name };
            change(current);
        });
        return new StackPanel
        {
            Classes = { "inspector-fields" },
            Children = { Field("Name", name), Field("Default", value) }
        };

        static Control Field(
            string title,
            Control input
        ) => AvaloniaInspectorControls.CreatePropertyRow(title, input);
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
                MinWidth = 0,
                ShowButtonSpinner = false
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
