using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorAction("animation/preview-pause", description = "Pause an editor animation preview.")]
internal sealed class PauseAnimationPreviewAction(AnimationDocuments documents) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
        => documents.ControlPreview(context.clientID, context.argument, static playback => playback.Pause());
}
