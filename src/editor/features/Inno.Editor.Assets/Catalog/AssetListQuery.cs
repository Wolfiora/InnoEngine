using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("assets/list", description = "Lists indexed files and directories with live action targets and import diagnostics.")]
internal sealed class AssetListQuery(AssetEditingModule assets) : EditorQuery<AssetEntry[]>
{
    /// <inheritdoc/>
    protected override AssetEntry[] Capture(EditorQueryContext context)
        => assets.pipeline.GetFileSystemEntries()
            .OrderBy(entry => entry.assetPath.ToString(), StringComparer.Ordinal)
            .Skip(context.offset)
            .Take(context.count)
            .Select(CaptureEntry)
            .ToArray();

    private AssetEntry CaptureEntry(AssetFileEntry entry)
    {
        AssetInfo? info = null;
        IAssetSourceSnapshot catalog = assets.pipeline;
        if (!entry.isDirectory) catalog.TryGetInfo(entry.assetPath, out info);
        return new AssetEntry(
            entry.assetPath.ToString(),
            entry.isDirectory,
            entry.isReadOnly,
            entry.identity.runtimeIdentity.HasValue ? EditorObjectReference.Capture(entry) : null,
            info?.persistentID,
            info?.stableAssetTypeID,
            info?.importerID,
            info?.status.ToString(),
            info?.diagnostics ?? []
        );
    }
}

internal sealed record AssetEntry(
    string path,
    bool isDirectory,
    bool isReadOnly,
    EditorObjectReference? target,
    Guid? assetID,
    Guid? typeID,
    string? importer,
    string? status,
    IReadOnlyList<string> diagnostics
);
