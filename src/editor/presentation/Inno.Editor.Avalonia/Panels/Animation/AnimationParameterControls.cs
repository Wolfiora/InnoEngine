using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Inno.Animation;
using Inno.Editor.Animation;

namespace Inno.Editor.Avalonia;

internal sealed class AnimationParameterControls(IReadOnlyCollection<AnimationParameter> parameters)
{
    internal (Control content, Func<HashSet<AnimationParameter>> read, Action<AnimationPlaybackView?, bool> update) CreateEditor(
        bool canEdit,
        Func<string, InspectorCollectionOrder> order,
        Action<AnimationParameter>? changeLive = null
    ) {
        var staged = new IReadOnlyList<AnimationParameter>[2];
        var updates = new Dictionary<Guid, Action<AnimationPlaybackView?, bool>>();
        var maps = new StackPanel { Spacing = 4, Children = { CreateMap(false), CreateMap(true) } };
        Control section = AvaloniaInspectorControls.CreateInspectorSection("Parameters", maps);
        return (section, Read, Update);

        HashSet<AnimationParameter> Read() => staged.SelectMany(static group => group).ToHashSet();

        void Update(
            AnimationPlaybackView? playback,
            bool writable
        ) {
            foreach (Action<AnimationPlaybackView?, bool> update in updates.Values)
            {
                update(playback, writable);
            }
        }

        Control CreateMap(bool isFloat)
        {
            string title = isFloat ? "Float" : "Bool";
            int kind = isFloat ? 1 : 0;
            AnimationParameter[] original = parameters.Where(parameter => parameter.isFloat == isFloat).ToArray();
            staged[kind] = original;
            var map = new InspectorListEditor<AnimationParameter>(
                title,
                original,
                (
                    _,
                    label,
                    parameter,
                    change
                ) =>
                {
                    Control field = ValueField(
                        parameter,
                        changeLive ?? change,
                        changeLive is null ? null : observe => updates[parameter.id] = observe
                    );
                    AutomationProperties.SetName(field, label.Text);
                    return field;
                },
                values =>
                {
                    HashSet<string> used = values.Concat(staged[1 - kind]).Select(item => item.name).ToHashSet(StringComparer.Ordinal);
                    int suffix = 1;
                    string key = title;
                    while (used.Contains(key))
                    {
                        key = $"{title} {++suffix}";
                    }
                    return new AnimationParameter { name = key, isFloat = isFloat };
                },
                values => staged[kind] = values,
                canEdit: canEdit || changeLive is not null,
                validate: (
                    _,
                    _,
                    candidate
                ) => ValidateName(staged.SelectMany(static group => group), candidate),
                getName: parameter => parameter.name,
                rename: changeLive is null && canEdit
                        ? (
                            parameter,
                            name
                        ) => parameter with { name = name }
                        : null,
                displayOrder: order(title),
                identity: parameter => parameter.id.ToString("N"),
                canChangeCount: changeLive is null
            );
            AutomationProperties.SetName(map, $"{title} parameters");
            return map;
        }
    }

    internal static Control CreatePreview(
        IReadOnlyCollection<AnimationParameter> parameters,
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

    private static string? ValidateName(
        IEnumerable<AnimationParameter> parameters,
        AnimationParameter candidate
    ) {
        if (string.IsNullOrWhiteSpace(candidate.name))
        {
            return "Enter a parameter name.";
        }
        return parameters.Any(parameter => parameter.id != candidate.id && parameter.name == candidate.name)
               ? "Animation parameter names must be unique."
               : null;
    }

    private static decimal DisplayNumber(float value) => (decimal)Math.Clamp((double)value, -1e27, 1e27);

    private static Control ValueField(
        AnimationParameter parameter,
        Action<AnimationParameter> change,
        Action<Action<AnimationPlaybackView?, bool>>? observe = null
    ) {
        bool updating = false;
        if (parameter.isFloat)
        {
            var number = new NumericUpDown
            {
                Value = DisplayNumber(parameter.defaultFloat),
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
                if (!updating && number.Value is { } value)
                {
                    change(parameter with { defaultFloat = (float)value });
                }
            };
            observe?.Invoke((
                playback,
                writable
            ) =>
            {
                float value = 0f;
                bool available = playback?.TryGetFloat(parameter.id, out value) == true;
                number.IsEnabled = available && writable;
                if (available && !number.IsKeyboardFocusWithin)
                {
                    updating = true;
                    number.SetCurrentValue(NumericUpDown.ValueProperty, DisplayNumber(value));
                    updating = false;
                }
            });
            return number;
        }
        var toggle = new CheckBox { IsChecked = parameter.defaultBool };
        AutomationProperties.SetName(toggle, parameter.name);
        toggle.IsCheckedChanged += (
            _,
            _
        ) =>
        {
            if (!updating)
            {
                change(parameter with { defaultBool = toggle.IsChecked == true });
            }
        };
        observe?.Invoke((
            playback,
            writable
        ) =>
        {
            bool value = false;
            bool available = playback?.TryGetBool(parameter.id, out value) == true;
            toggle.IsEnabled = available && writable;
            if (available)
            {
                updating = true;
                toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, value);
                updating = false;
            }
        });
        return toggle;
    }
}
