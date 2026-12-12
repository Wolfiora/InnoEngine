using System;
using System.Text.Json;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Animation;

[EditorAction(
    "animation/set-playback-parameter",
    transactional = true,
    description = "Sets one parameter in an exact Play Mode animation instance."
)]
internal sealed class SetPlaybackParameterAction(AnimationDocuments documents)
    : EditorAction<GameObject, AnimationPlaybackParameterEdit>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, AnimationPlaybackParameterEdit> context)
        => TryRead(context, out _, out _, out _)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Select a live controller instance with this parameter.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, AnimationPlaybackParameterEdit> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!TryRead(context, out GameObject? target, out AnimationLivePlayback? player, out float before)
            || target is null || player is null
        ) {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The controller instance is unavailable.");
        }
        AnimationPlaybackParameterEdit request = context.argument;
        AnimationParameter parameter = request.parameter;
        float after = parameter.isFloat ? parameter.defaultFloat : parameter.defaultBool ? 1f : 0f;
        if (before == after)
        {
            return EditorActionResult.Success();
        }

        var edit = new AnimationPlaybackParameterHistory.Entry(
            target.scene.identity.persistentID,
            target.identity.persistentID,
            request.assetID,
            request.generation,
            request.playback,
            parameter.id,
            parameter.isFloat,
            before,
            after
        );
        using var change = new EditorHistoryChange(
            AnimationPlaybackParameterHistory.KIND,
            EditorHistoryPayload.FromBytes(JsonSerializer.SerializeToUtf8Bytes(edit))
        );
        if (!edit.Set(player, after))
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The controller rejected the new parameter value.");
        }
        try
        {
            context.history.RecordApplied("Set Animation Parameter", change);
        }
        catch
        {
            _ = edit.Set(player, before);
            throw;
        }
        return EditorActionResult.Success();
    }

    private bool TryRead(
        EditorActionContext<GameObject, AnimationPlaybackParameterEdit> context,
        out GameObject? target,
        out AnimationLivePlayback? player,
        out float value
    ) {
        value = 0f;
        target = context.targets.Count == 1 ? context.targets[0] as GameObject : null;
        AnimationPlaybackParameterEdit request = context.argument;
        AnimationParameter parameter = request.parameter;
        player = target is null ? null : documents.FindPlayer(target, request.assetID);
        return player is not null && player.handle.runtimeGeneration == request.generation && player.handle.value == request.playback
               && !parameter.isTrigger && float.IsFinite(parameter.defaultFloat)
               && AnimationPlaybackParameterHistory.TryRead(player, parameter.id, parameter.isFloat, out value);
    }
}
