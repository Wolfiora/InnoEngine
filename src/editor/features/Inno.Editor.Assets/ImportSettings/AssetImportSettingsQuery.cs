using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorQuery("assets/import-settings", description = "Reads importer properties and the expected sidecar fingerprint.")]
internal sealed class AssetImportSettingsQuery(
    AssetPipeline assets,
    AssetImportSettingsEdits edits
) : EditorQuery<Guid, AssetImportSettingsRequest>
{
    /// <inheritdoc/>
    protected override AssetImportSettingsRequest Capture(EditorQueryContext<Guid> context)
    {
        if (!assets.TryGetInfo(context.argument, out AssetInfo? info) || info is null)
        {
            throw new InvalidOperationException("The asset is unavailable.");
        }
        AssetImportSettingsSnapshot snapshot = assets.GetImportSettings(info.assetPath);
        if (snapshot.value is null)
        {
            throw new InvalidOperationException("The asset has no editable import settings.");
        }
        return edits.CaptureRequest(snapshot.value, snapshot.fingerprint);
    }
}
