using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorAction("animation/preview-stop", description = "Stop an editor animation preview.")]
internal sealed class StopAnimationPreviewAction(AnimationDocuments documents) : EditorArgumentAction<Guid>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<Guid> context)
        => documents.ControlPreview(context.clientID, context.argument, null);
}
