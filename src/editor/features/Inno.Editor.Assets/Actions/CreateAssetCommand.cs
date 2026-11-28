using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(AssetActionIDs.C_CREATE_ASSET, transactional = true)]
internal sealed class CreateAssetCommand(AssetEditingModule edits) : EditorArgumentAction<AssetCreationRequest>
{
    /// <inheritdoc/>
    protected override EditorActionState Query(EditorActionArgumentContext<AssetCreationRequest> context)
        => edits.CanCreateAsset(context.argument.directory, context.argument.template)
           ? EditorActionState.enabled
           : new EditorActionState(true, false, unavailableReason: "The template or writable destination is unavailable.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetCreationRequest> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        AssetFileEntry created = edits.CreateAsset(context.argument.directory, context.argument.template);
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }
}
