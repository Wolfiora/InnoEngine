using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorAction("animation/preview-parameter", description = "Sets a controller parameter on a live animation preview.")]
internal sealed class SetAnimationPreviewParameterAction(AnimationDocuments documents) : EditorArgumentAction<AnimationPreviewParameter>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AnimationPreviewParameter> context)
        => documents.ControlPreview(
            context.clientID,
            context.argument.previewID,
            playback => playback.SetParameter(context.argument.parameter)
        );
}
