using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Inspector;

[PropertyDrawer(typeof(AssetObject), useForChildren: true, priority: 100)]
internal sealed class AssetReferencePropertyDrawer : IPropertyDrawer, IDisposable
{
    private const nuint C_SEARCH_BUFFER_SIZE = 256;
    private readonly object m_sync = new();
    private readonly AssetPipeline m_assets;
    private readonly Dictionary<string, string> m_searchByPath = new(StringComparer.Ordinal);
    private ConditionalWeakTable<Type, CandidatesBox> m_candidatesByType = new();

    internal AssetReferencePropertyDrawer(AssetPipeline assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        m_assets = assets;
        m_assets.changed += OnAssetsChanged;
    }

    /// <summary>
    /// Unsubscribes from the owning asset pipeline and releases generation-bound candidate caches.
    /// </summary>
    public void Dispose()
    {
        m_assets.changed -= OnAssetsChanged;
        lock (m_sync)
        {
            m_candidatesByType = new ConditionalWeakTable<Type, CandidatesBox>();
            m_searchByPath.Clear();
        }
    }

    /// <summary>
    /// Renders the value presentation for the current editor frame.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    public void Draw(PropertyDrawContext context)
    {
        Type assetType = context.propertyType;
        AssetCandidate[] candidates = GetCandidates(assetType);
        object? currentValue = context.GetValue();
        Guid persistentID = ReadPersistentID(currentValue);
        AssetCandidate? selected = Array.Find(candidates, candidate => candidate.persistentID == persistentID);
        string preview = persistentID == Guid.Empty
                         ? "None"
                         : currentValue is AssetObject { isMissing: true } missing
                           ? $"Missing {missing.GetType().Name} [{persistentID}]"
                           : selected is null ? $"Missing ({persistentID})" : selected.displayName;
        bool open = EditorUI.current.widgets.BeginBoundedCombo($"##{context.path}", preview);
        Vector2 dropMinimum = Gui.GetItemMinimum();
        Vector2 dropMaximum = Gui.GetItemMaximum();
        EditorDropWidgetResult drop = EditorDragDropRenderer.Target(
            context.interactions.For(
                InspectorInteractionIDs.C_ASSET_REFERENCE_AREA,
                new AssetReferenceDropTarget(assetType, persistentIDToAssign =>
                {
                    AssetCandidate? dropped = Array.Find(candidates, candidate => candidate.persistentID == persistentIDToAssign);
                    if (dropped is not null)
                    {
                        AssignAsset(context, assetType, dropped);
                    }
                })
            )
        );
        if (drop.isPreviewing && drop.status.canDrop)
        {
            EditorUI.current.widgets.DropTargetHighlight(dropMinimum, dropMaximum);
        }
        if (!open)
        {
            return;
        }
        try
        {
            string search = m_searchByPath.TryGetValue(context.path, out string? existingSearch) ? existingSearch : string.Empty;
            _ = EditorUI.current.widgets.SearchInput(context.path, "Search assets...", ref search, C_SEARCH_BUFFER_SIZE);
            m_searchByPath[context.path] = search;
            if (Gui.Selectable("None", persistentID == Guid.Empty))
            {
                context.SetValue(null);
            }
            for (int i = 0; i < candidates.Length; i++)
            {
                AssetCandidate candidate = candidates[i];
                if (!string.IsNullOrWhiteSpace(search)
                    && candidate.displayName.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0
                    && candidate.fullPath.IndexOf(search, StringComparison.OrdinalIgnoreCase) < 0
                ) {
                    continue;
                }

                if (Gui.Selectable($"{candidate.displayName}##{candidate.persistentID:N}", candidate.persistentID == persistentID))
                {
                    AssignAsset(context, assetType, candidate);
                }

                if (Gui.IsItemHovered() && EditorUI.current.widgets.BeginMenuTooltip())
                {
                    Gui.Text(candidate.fullPath);
                    EditorUI.current.widgets.EndMenuTooltip();
                }
            }
        }
        finally
        {
            EditorUI.current.widgets.EndBoundedCombo();
        }
    }

    private AssetCandidate[] GetCandidates(Type targetAssetType)
    {
        lock (m_sync)
        {
            if (m_candidatesByType.TryGetValue(targetAssetType, out CandidatesBox? cached))
            {
                return cached.candidates;
            }
            IReadOnlyList<AssetFileEntry> entries = m_assets.GetFileSystemEntries(includeDirectories: false);
            var candidates = new List<AssetCandidate>(entries.Count);
            for (int i = 0; i < entries.Count; i++)
            {
                AssetFileEntry entry = entries[i];
                if (!m_assets.TryGetAssetType(entry.assetPath, out Type? assetType)
                    || assetType is null
                    || !targetAssetType.IsAssignableFrom(assetType)
                ) {
                    continue;
                }

                if (m_assets.TryGetPersistentID(entry.assetPath, out Guid persistentID))
                {
                    string name = Path.GetFileNameWithoutExtension(entry.assetPath.localPath);
                    string displayName = $"{entry.assetPath.source.value}:{name}";
                    candidates.Add(new AssetCandidate(entry.assetPath, persistentID, displayName, entry.assetPath.ToString()));
                }
            }

            candidates.Sort(static (
                left,
                right
            ) => string.Compare(left.displayName, right.displayName, StringComparison.OrdinalIgnoreCase));
            AssetCandidate[] result = candidates.ToArray();
            m_candidatesByType.Add(targetAssetType, new CandidatesBox(result));
            return result;
        }
    }

    private void AssignAsset(
        PropertyDrawContext context,
        Type assetType,
        AssetCandidate candidate
    ) {
        if (ReadPersistentID(context.GetValue()) == candidate.persistentID)
        {
            return;
        }
        object asset = m_assets.Load(candidate.assetPath, assetType);
        context.SetValue(asset);
    }

    private void OnAssetsChanged(AssetChangeSet changes)
    {
        lock (m_sync)
        {
            m_candidatesByType = new ConditionalWeakTable<Type, CandidatesBox>();
        }
    }

    private static Guid ReadPersistentID(object? reference) => reference is AssetObject asset ? asset.identity.persistentID : Guid.Empty;

    private sealed record AssetCandidate(
        AssetPath assetPath,
        Guid persistentID,
        string displayName,
        string fullPath
    );

    private sealed record CandidatesBox(AssetCandidate[] candidates);
}
