using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorAction("animation/preview-seek", description = "Seek an editor animation preview.")]
internal sealed class SeekAnimationPreviewAction(AnimationDocuments documents) : EditorArgumentAction<AnimationPreviewSeek>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AnimationPreviewSeek> context)
        => documents.ControlPreview(context.clientID, context.argument.previewID, playback => playback.Seek(context.argument.seconds));
}
