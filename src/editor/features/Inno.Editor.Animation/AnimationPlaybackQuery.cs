using System;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Animation;

[EditorQuery("animation/playback", description = "Reads a projected Play object's unique controller instance for an asset.")]
internal sealed class AnimationPlaybackQuery(
    AnimationDocuments documents,
    SceneQueries queries
) : EditorQuery<Guid, AnimationPlaybackView?>
{
    /// <inheritdoc/>
    protected override AnimationPlaybackView? Capture(EditorQueryContext<Guid> context)
        => documents.GetPlayback(queries, context.target, context.argument);
}
