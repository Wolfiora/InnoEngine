using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction("assets/reimport", description = "Reimports one indexed source file and reports the resulting artifact status.")]
internal sealed class ReimportAssetAction(AssetEditingModule assets) : EditorAction<AssetFileEntry>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        AssetFileEntry entry = context.target;
        if (entry.isDirectory || entry.isReadOnly || !assets.pipeline.TryGetFileSystemEntry(entry.assetPath, out AssetFileEntry current)
            || !ReferenceEquals(current, entry)
        ) {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Select a current writable source file.");
        }
        context.cancellationToken.ThrowIfCancellationRequested();
        bool imported = assets.pipeline.Import(entry.assetPath);
        assets.pipeline.TryGetInfo(entry.assetPath, out AssetInfo? info);
        if (!imported || info?.status != AssetImportStatus.Imported)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Failed,
                info?.diagnostics.FirstOrDefault()
                ?? $"Could not import {entry.assetPath} ({info?.status})."
            );
        }
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string>
        {
            ["path"] = entry.assetPath.ToString(),
            ["assetID"] = info.persistentID.ToString("D"),
            ["status"] = info.status.ToString()
        });
    }
}
