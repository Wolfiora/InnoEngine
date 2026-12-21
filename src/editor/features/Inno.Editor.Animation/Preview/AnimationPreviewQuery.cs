using System;
using Inno.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorQuery("animation/preview-state", description = "Reads the current time and controller state for an animation preview ID.")]
internal sealed class AnimationPreviewQuery(AnimationDocuments documents) : EditorQuery<Guid, AnimationPreviewState>
{
    /// <inheritdoc/>
    protected override AnimationPreviewState Capture(EditorQueryContext<Guid> context)
    {
        AnimationDocuments.Preview preview = documents.GetPreview(context.argument);
        return new AnimationPreviewState(
            preview.source.assetID,
            preview.playback.isPlaying,
            preview.playback.seconds,
            preview.playback.status
        );
    }
}

internal sealed record AnimationPreviewState(
    Guid assetID,
    bool playing,
    double seconds,
    AnimationControllerStatus status
);
