using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.C_CREATE_ASSET,
    transactional = true,
    description = "Creates a new asset of the requested type in a project folder."
)]
internal sealed class CreateAssetCommand(AssetEditingModule edits) : EditorArgumentAction<AssetCreationRequest>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionArgumentContext<AssetCreationRequest> context)
        => edits.CanCreateAsset(context.argument.directory, context.argument.template)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The template or writable destination is unavailable.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AssetCreationRequest> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        AssetFileEntry created = edits.CreateAsset(context.argument.directory, context.argument.template);
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }
}
