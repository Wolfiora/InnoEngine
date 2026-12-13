using System;
using System.Text.Json;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Animation;

[EditorAction(
    "animation/set-playback-parameter",
    transactional = true,
    description = "Sets one parameter in an animator's isolated Play Mode instance."
)]
internal sealed class SetPlaybackParameterAction(SceneEdits edits) : EditorAction<GameComponent, AnimationParameter>
{
    private readonly AnimationParameterReader m_animationParameterReader = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameComponent, AnimationParameter> context)
        => TryRead(context, out _, out _)
           ? new EditorActionAvailability()
           : new EditorActionAvailability("Select a running Animator with this parameter.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameComponent, AnimationParameter> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        if (!TryRead(context, out GameComponent? target, out float before) || target is not IAnimationControllerPlayer player)
        {
            return new EditorActionResult(EditorActionStatus.TargetUnavailable, "The running Animator is unavailable.");
        }
        AnimationParameter parameter = context.argument;
        float after = parameter.isFloat ? parameter.defaultFloat : parameter.defaultBool ? 1f : 0f;
        if (before == after)
        {
            return new EditorActionResult();
        }

        var edit = new AnimationPlaybackParameterHistory.Entry(
            target.gameObject.scene.identity.persistentID,
            target.identity.persistentID,
            player.controller!.identity.persistentID,
            player.playbackStatus.playbackID,
            parameter.id,
            parameter.isFloat,
            before,
            after
        );
        using var change = new EditorHistoryChange(
            AnimationPlaybackParameterHistory.KIND,
            new EditorHistoryPayload(JsonSerializer.SerializeToUtf8Bytes(edit))
        );
        if (!edit.Set(edits, after))
        {
            return new EditorActionResult(EditorActionStatus.Conflict, "The Animator rejected the new parameter value.");
        }
        try
        {
            context.history.RecordApplied("Set Animation Parameter", change);
        }
        catch
        {
            _ = edit.Set(edits, before);
            throw;
        }
        return new EditorActionResult();
    }

    private bool TryRead(
        EditorActionContext<GameComponent, AnimationParameter> context,
        out GameComponent? target,
        out float value
    ) {
        value = 0f;
        target = context.targets.Count == 1 ? context.targets[0] as GameComponent : null;
        AnimationParameter parameter = context.argument;
        return target is { isDestroyed: false } && edits.AccessPlayComponent(target.identity.persistentID) == target
               && target is IAnimationControllerPlayer { controller: { isMissing: false } } player
               && player.playbackStatus.playbackID != Guid.Empty
               && float.IsFinite(parameter.defaultFloat)
               && m_animationParameterReader.TryRead(player, parameter.id, parameter.isFloat, out value);
    }
}
