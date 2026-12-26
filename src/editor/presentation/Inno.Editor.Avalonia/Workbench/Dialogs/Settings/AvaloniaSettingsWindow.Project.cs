using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Settings;
using Inno.Editor.Assets;
using Inno.Editor.SettingsEditing;
using Inno.Input;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Layers;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaSettingsWindow
{
    private Control? CreateProjectField(SettingsField field)
    {
        if (field.project is not { } definition)
        {
            return null;
        }
        void Changed() => m_session.UpdateDirty(field);

        return m_session.GetValue(definition) switch
        {
            GamePresentationSettings presentation => DisplaySettings(presentation, Changed),
            GameTimeSettings time => TimeSettings(time, Changed),
            InputProjectSettings input => InputProfileField(input, field),
            ProjectIdentitySettings identity => NameEditor(
                "Project ID",
                identity.projectId,
                "Set",
                value =>
                {
                    identity.projectId = value;
                    Changed();
                }
            ),
            GameTagCatalog tags => TagSettings(tags, Changed),
            GameLayerCatalog layers => LayerSettings(layers, Changed),
            _ => null
        };
    }

    private ComboBox? InputProfileField(
        InputProjectSettings settings,
        SettingsField field
    ) {
        if (!m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null)
        {
            return null;
        }
        IAssetLookup lookup = assets.pipeline.ForScope(AssetDeploymentScope.Runtime);
        string? token = settings.profile is { } profile
                        ? ReadChoices().FirstOrDefault(choice => choice.persistentID == profile.identity.persistentID).token
                          ?? string.Empty
                        : null;
        return new AvaloniaFormFields(m_resolveAssetDrag).SelectAssetReference(field.label, token, ReadChoices, SelectProfile);

        IReadOnlyList<AssetReferenceChoice> ReadChoices()
            => assets.GetReferenceChoices(typeof(InputActionProfile), AssetDeploymentScope.Runtime);

        void SelectProfile(string? selected)
        {
            InputActionProfile? value = null;
            if (selected is not null)
            {
                AssetReferenceChoice choice = ReadChoices().FirstOrDefault(candidate => candidate.token == selected);
                if (choice.persistentID == Guid.Empty
                    || !lookup.TryLoad(choice.persistentID, out value)
                    || value is not { isMissing: false }
                ) {
                    m_error.Text = "The selected input action profile is unavailable.";
                    m_error.IsVisible = true;
                    RenderPage();
                    return;
                }
            }
            settings.profile = value;
            m_error.IsVisible = false;
            m_session.UpdateDirty(field);
            UpdateButtons();
        }
    }

    private StackPanel TimeSettings(
        GameTimeSettings value,
        Action changed
    ) {
        var panel = new StackPanel { Spacing = 6 };
        AddRate("Target frame rate (FPS)", value.targetFrameRate, 1, rate => value.targetFrameRate = rate);
        AddRate("Fixed frame rate (Hz)", value.fixedFrameRate, 4, rate => value.fixedFrameRate = rate);
        return panel;

        void AddRate(
            string label,
            int rate,
            int minimum,
            Action<int> apply
        ) {
            NumericUpDown input = PositiveInt(rate, number =>
            {
                apply(number);
                changed();
            });
            input.Minimum = minimum;
            input.Maximum = GameTimeSettings.MAX_RATE;
            AutomationProperties.SetName(input, label);
            panel.Children.Add(new TextBlock { Text = label });
            panel.Children.Add(input);
        }
    }

    private StackPanel DisplaySettings(
        GamePresentationSettings value,
        Action changed
    ) {
        NumericUpDown width = PositiveInt(value.referenceWidth, number =>
        {
            value.referenceWidth = number;
            changed();
        });
        NumericUpDown height = PositiveInt(value.referenceHeight, number =>
        {
            value.referenceHeight = number;
            changed();
        });
        CheckBox preserve = Check(value.preserveAspectRatio, enabled =>
        {
            value.preserveAspectRatio = enabled;
            width.IsEnabled = enabled;
            height.IsEnabled = enabled;
            changed();
        });
        preserve.Content = "Preserve aspect ratio";
        width.IsEnabled = height.IsEnabled = value.preserveAspectRatio;
        AutomationProperties.SetName(width, "Reference width");
        AutomationProperties.SetName(height, "Reference height");
        var display = new StackPanel { Spacing = 6 };
        display.Children.Add(preserve);
        display.Children.Add(new TextBlock { Text = "Reference width" });
        display.Children.Add(width);
        display.Children.Add(new TextBlock { Text = "Reference height" });
        display.Children.Add(height);
        return display;
    }

    private StackPanel TagSettings(
        GameTagCatalog tags,
        Action changed
    ) {
        var content = new StackPanel { Spacing = 6 };
        content.Children.Add(
            NameEditor("New tag", string.Empty, "Add", value =>
            {
                if (!tags.Add(value))
                {
                    throw new ArgumentException($"Tag '{value.Trim()}' is already defined.");
                }
                changed();
            })
        );
        foreach (string tag in tags.GetTags())
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            row.Children.Add(new TextBlock { Text = tag, VerticalAlignment = VerticalAlignment.Center });
            if (!string.Equals(tag, GameObject.DEFAULT_TAG, StringComparison.Ordinal))
            {
                row.Children.Add(
                    RemoveButton($"Remove tag {tag}", () =>
                    {
                        _ = tags.Remove(tag);
                        changed();
                    })
                );
            }
            content.Children.Add(row);
        }
        return content;
    }

    private StackPanel LayerSettings(
        GameLayerCatalog layers,
        Action changed
    ) {
        var content = new StackPanel { Spacing = 8 };
        GameLayer[] available = Enumerable.Range(1, GameLayer.MAX_COUNT - 1)
            .Select(static index => new GameLayer(index))
            .Where(layer => !layers.IsDefined(layer))
            .ToArray();
        if (available.Length > 0)
        {
            var slots = new ComboBox
            {
                ItemsSource = available.Select(static layer => $"Slot {layer.index.ToString(CultureInfo.InvariantCulture)}").ToArray(),
                SelectedIndex = 0
            };
            AutomationProperties.SetName(slots, "Available layer slots");
            content.Children.Add(slots);
            content.Children.Add(
                NameEditor("New layer", string.Empty, "Add", name =>
                {
                    layers.Define(available[slots.SelectedIndex], name);
                    changed();
                })
            );
        }
        foreach (GameLayerDefinition definition in layers.GetDefinitions())
        {
            string slot = definition.layer.index.ToString(CultureInfo.InvariantCulture);
            content.Children.Add(new TextBlock { Text = $"Slot {slot}" });
            if (definition.layer == GameLayer.defaultLayer)
            {
                content.Children.Add(new TextBlock { Text = definition.name });
                continue;
            }
            content.Children.Add(
                NameEditor(
                    $"Layer {slot} name",
                    definition.name,
                    "Rename",
                    name =>
                    {
                        layers.Define(definition.layer, name);
                        changed();
                    }
                )
            );
            content.Children.Add(
                RemoveButton($"Remove layer {slot}", () =>
                {
                    _ = layers.Remove(definition.layer);
                    changed();
                })
            );
        }
        return content;
    }

    private StackPanel NameEditor(
        string label,
        string initialValue,
        string action,
        Action<string> commit
    ) {
        var input = new TextBox { Text = initialValue, PlaceholderText = label, MaxLength = 128 };
        AutomationProperties.SetName(input, label);
        var trigger = new Button { Content = action };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Add(row, input, row: 0, column: 0);
        Add(row, trigger, row: 0, column: 1);
        trigger.Click += (
            _,
            _
        ) => Commit();
        input.KeyDown += (
            _,
            args
        ) =>
        {
            if (args.Key == Key.Enter)
            {
                args.Handled = true;
                Commit();
            }
        };
        return new StackPanel { Spacing = 4, Children = { row, error } };

        void Commit()
        {
            try
            {
                commit(input.Text ?? string.Empty);
                RenderPage();
            }
            catch (ArgumentException exception)
            {
                error.Text = exception.Message;
                error.IsVisible = true;
            }
        }
    }

    private Button RemoveButton(
        string label,
        Action remove
    ) {
        var button = new Button { Content = "Remove" };
        AutomationProperties.SetName(button, label);
        button.Click += (
            _,
            _
        ) =>
        {
            remove();
            RenderPage();
        };
        return button;
    }
}
