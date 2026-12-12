using System;
using Inno.Animation;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Animation;

[EditorQuery("animation/playback", description = "Reads the unique Play Mode controller instance of an asset on a scene object.")]
internal sealed class AnimationPlaybackQuery(
    AnimationDocuments documents,
    IEditorInteractionHost interactions
) : EditorQuery<Guid, AnimationPlaybackQuery.Snapshot?>
{
    /// <inheritdoc/>
    protected override Snapshot? Capture(EditorQueryContext<Guid> context)
    {
        EditorObjectReference reference = context.target;
        if (!interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? resolved)
            || resolved is not GameObject target || target.identity.persistentID != reference.persistentID
            || documents.FindPlayer(target, context.argument) is not { } player
        ) {
            return null;
        }
        AnimationParameter[] parameters = player.GetParameters();
        foreach (ref AnimationParameter parameter in parameters.AsSpan())
        {
            if (parameter.isFloat && player.TryGetFloat(parameter.id, out float value))
            {
                parameter.defaultFloat = value;
            }
            else if (player.TryGetBool(parameter.id, out bool flag))
            {
                parameter.defaultBool = flag;
            }
        }
        return new Snapshot(player.handle.runtimeGeneration, player.handle.value, player.playbackStatus, parameters);
    }

    internal sealed record Snapshot(
        uint generation,
        ulong playback,
        AnimationControllerStatus status,
        AnimationParameter[] parameters
    );
}
