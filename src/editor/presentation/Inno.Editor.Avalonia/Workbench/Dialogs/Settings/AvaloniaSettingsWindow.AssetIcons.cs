using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Editor.Icons;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaSettingsWindow
{
    internal void RefreshAssetIconFields()
    {
        (long catalog, long assets) revision = (m_icons.catalogVersion, m_icons.assetRevision);
        if (m_iconRevision == revision)
        {
            return;
        }
        m_iconRevision = revision;
        if (m_page is { } page && page.settings.Any(static field => field.editor is AssetIconSetting))
        {
            RenderPage();
        }
    }

    private bool MatchesAssetIconType(string query)
        => m_icons.ReadTypes().Any(type => type.fullName.Contains(query, StringComparison.OrdinalIgnoreCase));

    private void AddAssetIconFields(
        SettingsField field,
        EditorSettingObject value
    ) {
        IReadOnlyDictionary<Guid, string> overrides = AssetIconSetting.Read(value);
        IReadOnlyList<EditorIconType> types = m_icons.ReadTypes();
        IReadOnlyList<EditorIcon> available = m_icons.ReadIcons();
        ILookup<string, EditorIconType> names = types.ToLookup(static type => type.name, StringComparer.Ordinal);
        foreach (EditorIconType type in types)
        {
            string label = names[type.name].Skip(1).Any() ? type.fullName : type.name;
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 8 };
            var name = new TextBlock
            {
                Text = label,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(name, type.fullName);
            Add(row, name, row: 0, column: 0);
            Add(row, CreateAssetIconPicker(field, value, overrides, type, label, available), row: 0, column: 1);
            m_fields.Children.Add(row);
        }
        if (types.Count == 0)
        {
            m_fields.Children.Add(new TextBlock { Classes = { "secondary" }, Text = "No types are available." });
        }
    }

    private ComboBox CreateAssetIconPicker(
        SettingsField field,
        EditorSettingObject value,
        IReadOnlyDictionary<Guid, string> overrides,
        EditorIconType type,
        string label,
        IReadOnlyList<EditorIcon> available
    ) {
        EditorIcon defaultIcon = m_icons.Resolve(type.defaultIconID);
        string defaultLabel = defaultIcon.id == type.defaultIconID
                              ? defaultIcon.label
                              : $"{type.defaultIconID} unavailable";
        var defaultChoice = new IconChoice($"Default ({defaultLabel})", defaultIcon, null);
        List<IconChoice> choices =
        [
            defaultChoice,
            ..available.Select(static icon => new IconChoice(icon.label, icon, icon.id))
        ];
        IconChoice selected = defaultChoice;
        if (overrides.TryGetValue(type.id, out string? selectedID))
        {
            if (choices.Find(choice => choice.id == selectedID) is { } existing)
            {
                selected = existing;
            }
            else
            {
                selected = new IconChoice($"{selectedID} unavailable", EditorIcons.Resolve(null), selectedID);
                choices.Add(selected);
            }
        }
        var picker = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = choices,
            ItemTemplate = new FuncDataTemplate<IconChoice>(static (
                choice,
                _
            ) => EditorIcons.Label(choice.icon, choice.label)),
            SelectedItem = selected
        };
        AutomationProperties.SetName(picker, $"{label} icon");
        picker.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (picker.SelectedItem is IconChoice choice)
            {
                AssetIconSetting.Set(value, type.id, choice.id);
                m_session.UpdateDirty(field);
                UpdateButtons();
            }
        };
        return picker;
    }

    private sealed record IconChoice(
        string label,
        EditorIcon icon,
        string? id
    );
}
