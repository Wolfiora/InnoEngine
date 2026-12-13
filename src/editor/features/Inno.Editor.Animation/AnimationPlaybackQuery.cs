using System;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Animation;

[EditorQuery("animation/playback", description = "Reads the unique Play Mode controller instance of an asset on a scene object.")]
internal sealed class AnimationPlaybackQuery(
    AnimationDocuments documents,
    IEditorInteractionHost interactions
) : EditorQuery<Guid, AnimationLivePlayback?>
{
    /// <inheritdoc/>
    protected override AnimationLivePlayback? Capture(EditorQueryContext<Guid> context)
    {
        EditorObjectReference reference = context.target;
        return interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? resolved)
               && resolved is GameObject target && target.identity.persistentID == reference.persistentID
               ? documents.FindPlayer(target, context.argument)
               : null;
    }
}
