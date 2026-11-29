using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(AssetActionIDs.C_IMPORT_SETTINGS, transactional = true)]
internal sealed class ApplyAssetImportSettingsAction(AssetImportSettingsEdits edits)
    : EditorAction<AssetFileEntry, AssetImportSettingsRequest>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, AssetImportSettingsRequest> context)
        => edits.QueryRequest(context.target, context.argument);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, AssetImportSettingsRequest> context)
        => edits.ApplyRequest(context);
}
