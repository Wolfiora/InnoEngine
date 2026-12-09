using System;
using System.IO;
using Avalonia.Controls;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private bool TryRefreshAssetSelection()
    {
        object? selected = m_interactions.selection.selectedTarget;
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
        if (m_interactions.selection.count > 1)
        {
            m_inspectorProperties.Children.Add(
                CreateInspectorTitleHeader(
                    EditorIcons.Create(EditorIcons.Resolve(IconIDs.FILE)),
                    $"{m_interactions.selection.count} selected"
                )
            );
            return true;
        }

        if (selected is AssetFileEntry { isDirectory: true } folder)
        {
            m_inspectorProperties.Children.Add(CreateInspectorTitleHeader(EditorIcons.Create(EditorIcons.FOLDER), folder.name, "Folder"));
            return true;
        }

        AssetPath path = selected is AssetFileEntry file ? file.assetPath : ((AssetObject)selected).assetPath;
        if (!path.isValid)
        {
            m_inspectorProperties.Children.Add(
                CreateInspectorTitleHeader(EditorIcons.Create(EditorIcons.Resolve(IconIDs.FILE)), selected.GetType().Name)
            );
            return true;
        }

        AssetInfo? info = null;
        string kind = "File";
        if (m_interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null)
        {
            _ = assets.pipeline.TryGetInfo(path, out info);
            if (assets.pipeline.TryGetAssetType(path, out Type? type) && type is not null)
            {
                kind = type.Name;
            }
        }
        m_inspectorProperties.Children.Add(CreateInspectorAssetHeader(path, kind));
        if (info?.diagnostics.Count > 0)
        {
            var diagnostics = new StackPanel { Classes = { "inspector-fields" } };
            foreach (string diagnostic in info.diagnostics)
            {
                diagnostics.Children.Add(InspectorLabel(diagnostic));
            }
            m_inspectorProperties.Children.Add(diagnostics);
        }
        return true;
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
