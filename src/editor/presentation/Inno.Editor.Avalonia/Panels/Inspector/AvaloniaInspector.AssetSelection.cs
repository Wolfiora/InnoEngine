using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private bool TryRefreshAssetSelection(
        object? selected,
        int count
    ) {
        if (selected is not (AssetFileEntry or AssetObject))
        {
            return false;
        }

        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_inspectorSelection = [];
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();
        if (count > 1)
        {
            m_inspectorHeader.Content = CreateInspectorTitleHeader(
                EditorIcons.Create(EditorIcons.Resolve(IconIDs.FILE)),
                $"{count} selected"
            );
            return true;
        }

        if (selected is AssetFileEntry { isDirectory: true } folder)
        {
            m_inspectorHeader.Content = CreateInspectorTitleHeader(EditorIcons.Create(EditorIcons.FOLDER), folder.name, "Folder");
            return true;
        }

        AssetPath path = selected is AssetFileEntry file ? file.assetPath : ((AssetObject)selected).assetPath;
        if (!m_interactions.TryGetModule(out AssetFallbackInspection? inspection) || inspection is null)
        {
            return false;
        }
        var (kind, rows, diagnostics) = inspection.Inspect(path, selected as AssetObject);
        m_inspectorHeader.Content = path.isValid
                                    ? CreateInspectorAssetHeader(path, kind)
                                    : CreateInspectorTitleHeader(EditorIcons.Create(EditorIcons.Resolve(IconIDs.FILE)), kind);
        AddFallbackRows(rows, diagnostics);
        return true;
    }

    private void AddFallbackRows(
        IReadOnlyList<(string label, string value)> rows,
        IReadOnlyList<string> diagnostics
    ) {
        if (rows.Count == 0 && diagnostics.Count == 0)
        {
            return;
        }
        var fields = new StackPanel { Classes = { "inspector-fields" } };
        foreach ((string label, string value) in rows)
        {
            fields.Children.Add(
                CreateInspectorPropertyRow(label, new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap })
            );
        }
        foreach (string diagnostic in diagnostics)
        {
            fields.Children.Add(new TextBlock { Text = diagnostic, TextWrapping = TextWrapping.Wrap });
        }
        m_inspectorProperties.Children.Add(fields);
    }

    private Control CreateInspectorAssetHeader(
        AssetPath path,
        string kind
    ) => CreateInspectorTitleHeader(
        CreateTrackedIcon(icons => icons.GetAssetIcon(path), IconIDs.FILE),
        Path.GetFileName(path.localPath),
        kind
    );
}
