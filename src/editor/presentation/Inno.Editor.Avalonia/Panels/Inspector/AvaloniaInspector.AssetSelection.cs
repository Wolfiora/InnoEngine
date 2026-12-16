using System;
using System.Collections.Generic;
using System.IO;
using Avalonia.Controls;
using Avalonia.Media;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Editor.Annotations;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private Action? m_updateNativeDocumentActions;

    private bool TryRefreshAssetChild(
        object? selected,
        int count
    ) {
        if (count != 1 || selected is not AssetObject asset
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || assets.pipeline.GetChildInfo(asset.identity.persistentID) is not { } child
            || !m_interactions.TryGetModule(out AssetFallbackInspection? fallback) || fallback is null
        ) {
            return false;
        }
        FinishInspectorEdit();
        ClearPropertyDrawers();
        m_inspectorSelection = [];
        m_typeIcons.Clear();
        m_inspectorInputs.Clear();
        m_inspectorProperties.Children.Clear();

        var (kind, rows, _) = fallback.Inspect(default, asset);
        m_inspectorHeader.Content = CreateInspectorTitleHeader(
            CreateTrackedIcon(
                icons => (
                    child.presentation.iconID is { } iconID
                    ? icons.Resolve(iconID)
                    : icons.GetTypeIcon(child.stableTypeID)
                ),
                IconIDs.FILE
            ),
            child.presentation.displayName,
            asset.isMissing ? "Missing · " + kind : kind
        );
        AddFallbackRows([("Source", child.sourcePath.ToString()), .. rows], []);
        return true;
    }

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
                EditorIcon.Create(EditorIcon.Resolve(IconIDs.FILE)),
                $"{count} selected"
            );
            return true;
        }

        if (selected is AssetFileEntry { isDirectory: true } folder)
        {
            m_inspectorHeader.Content = CreateInspectorTitleHeader(EditorIcon.Create(EditorIcon.FOLDER), folder.name, "Folder");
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
                                    : CreateInspectorTitleHeader(EditorIcon.Create(EditorIcon.Resolve(IconIDs.FILE)), kind);
        if (!TryAddDocumentInspector(path, selected))
        {
            AddFallbackRows(rows, diagnostics);
        }
        if (m_interactions.TryGetModule(out AssetEditingModule? assets) && assets is not null
            && assets.pipeline.TryGetAssetType(path, out Type? assetType)
        ) {
            if (assetType == typeof(AudioClipAsset))
            {
                TryAddAudioClipPreview(path, assets.pipeline);
            }
            TryAddAudioMixer(path, assetType);
        }
        return true;
    }

    private bool TryAddDocumentInspector(
        AssetPath path,
        object selected
    ) {
        if (
            !path.isValid || !IsInspectorVisible()
            || Path.GetExtension(path.localPath).Equals(".iasset", StringComparison.OrdinalIgnoreCase)
            || (path.source == AssetSourceID.project && selected is AssetFileEntry { isReadOnly: true })
            || !m_interactions.TryGetModule(out AssetEditingModule? assets) || assets is null
            || !assets.pipeline.TryGetInfo(path, out AssetInfo? info) || info is null || info.status == AssetImportStatus.Missing
            || !assets.pipeline.TryGetAssetType(path, out Type? assetType) || assetType is null
        ) {
            return false;
        }
        try
        {
            if (m_interactions.OpenDocumentInspector(assetType, path, info.persistentID, TrackInspectorSelection()) is not { } inspector)
            {
                return false;
            }
            var target = new EditorInspectorTarget(assetPath: path, documentID: inspector.documentID, assetID: info.persistentID);
            m_inspectorProperties.Children.Add(CreateRegisteredControls(inspector.content, target)!);
            if (inspector.documentID != Guid.Empty)
            {
                if (assetType == typeof(MaterialAsset))
                {
                    AddMaterialParameters(target);
                }
                m_inspectorProperties.Children.Add(CreateDataAssetActions(inspector.documentID, nativeDocument: true));
            }
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            m_inspectorProperties.Children.Add(InspectorLabel(error.Message));
            return false;
        }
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
