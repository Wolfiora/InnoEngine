using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Icons;
using Inno.Editor.Interactions;
using Inno.Text.Assets;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    internal bool TryRefreshFontAsset()
    {
        if (m_interactions.selection.selectedTarget is not AssetFileEntry { isDirectory: false } entry
            || AssetScopeRules.ReadPathScope(entry.assetPath) != AssetDeploymentScope.AuthoringOnly
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || !assets.pipeline.TryGetInfo(entry.assetPath, out AssetInfo? info) || info?.importerID != FontImporter.IMPORTER_ID
            || !m_interactions.TryGetModule(out AssetImportSettingsEdits? edits) || edits is null
        ) {
            return false;
        }

        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_inspectorSelection = [];
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();
        var content = new StackPanel { Margin = new Thickness(8), Spacing = 5 };
        m_inspectorProperties.Children.Add(content);
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        heading.Children.Add(CreateTrackedIcon(icons => icons.GetAssetIcon(info.assetPath), IconIDs.FONT));
        heading.Children.Add(InspectorLabel(entry.name));
        content.Children.Add(heading);
        foreach (string diagnostic in info.diagnostics)
        {
            content.Children.Add(InspectorLabel(diagnostic));
        }
        try
        {
            AssetImportSettingsSnapshot snapshot = assets.pipeline.GetImportSettings(entry.assetPath);
            if (snapshot.value is FontImportSettings font)
            {
                RenderFontGlyphs(content, entry, edits, font, snapshot.fingerprint);
            }
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            content.Children.Add(InspectorLabel(error.Message));
        }
        return true;
    }

    private void RenderFontGlyphs(
        StackPanel content,
        AssetFileEntry entry,
        AssetImportSettingsEdits edits,
        FontImportSettings font,
        string fingerprint
    ) {
        content.Children.Add(InspectorLabel("Named glyphs"));
        var rows = new StackPanel { Spacing = 5 };
        content.Children.Add(rows);
        List<(TextBox id, TextBox glyph)> inputs = [];
        bool readOnly = entry.isReadOnly;
        foreach ((string id, string glyph) in font.namedGlyphs.OrderBy(static pair => pair.Key, StringComparer.Ordinal))
        {
            AddRow(id, glyph);
        }
        if (readOnly)
        {
            if (inputs.Count == 0)
            {
                rows.Children.Add(InspectorLabel("No named glyphs"));
            }
            return;
        }

        EditorObjectReference target = EditorObjectReference.Capture(entry);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        var add = new Button { Content = "Add Glyph" };
        var apply = new Button { Content = "Apply" };
        add.Click += (
            _,
            _
        ) => AddRow(string.Empty, string.Empty);
        apply.Click += (
            _,
            _
        ) =>
        {
            var settings = new FontImportSettings();
            foreach ((TextBox id, TextBox glyph) in inputs)
            {
                string name = id.Text?.Trim() ?? string.Empty;
                string text = glyph.Text ?? string.Empty;
                if (!EditorFontIcons.IsValidID(name) || string.IsNullOrWhiteSpace(text) || !settings.namedGlyphs.TryAdd(name, text))
                {
                    m_reportStatus("Each glyph requires a unique namespaced ID and Unicode text.");
                    return;
                }
            }
            ExecuteDataAssetRequest(
                m_interactions.CreateRequest(AssetActionIDs.IMPORT_SETTINGS, edits.CaptureRequest(settings, fingerprint), [target])
            );
        };
        actions.Children.Add(add);
        actions.Children.Add(apply);
        content.Children.Add(actions);

        void AddRow(
            string id,
            string glyph
        ) {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*,Auto"), ColumnSpacing = 5 };
            var name = new TextBox { Text = id, PlaceholderText = "namespace:name", IsReadOnly = readOnly };
            var text = new TextBox { Text = glyph, PlaceholderText = "Unicode text", IsReadOnly = readOnly };
            AutomationProperties.SetName(name, "Glyph ID");
            AutomationProperties.SetName(text, "Glyph text");
            inputs.Add((name, text));
            row.Children.Add(name);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            if (!readOnly)
            {
                var remove = new Button { Content = "Remove" };
                remove.Click += (
                    _,
                    _
                ) =>
                {
                    _ = inputs.Remove((name, text));
                    _ = rows.Children.Remove(row);
                };
                Grid.SetColumn(remove, 2);
                row.Children.Add(remove);
            }
            rows.Children.Add(row);
        }
    }
}
