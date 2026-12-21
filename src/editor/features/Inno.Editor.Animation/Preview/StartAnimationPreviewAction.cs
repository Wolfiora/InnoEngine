using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorAction("animation/preview-start", description = "Start an editor animation preview.")]
internal sealed class StartAnimationPreviewAction(AnimationDocuments documents) : EditorArgumentAction<AnimationPreviewStart>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AnimationPreviewStart> context)
        => documents.StartPreview(context.clientID, context.argument);
}
