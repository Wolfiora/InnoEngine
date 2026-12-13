using System;
using System.Text.Json;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Animation;

[EditorHistoryHandler(KIND)]
internal sealed class AnimationPlaybackParameterHistory(SceneEdits edits) : EditorHistoryHandler
{
    internal const string KIND = "inno.animation/playback-parameter";

    /// <inheritdoc/>
    protected override void Validate(EditorHistoryChange change) => _ = Decode(change);

    /// <inheritdoc/>
    protected override EditorHistoryAvailability Query(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        Entry entry = Decode(change);
        return edits.AccessPlayComponent(entry.component) is { } target && entry.Matches(target)
               && target is IAnimationControllerPlayer player && TryRead(player, entry.parameter, entry.isFloat, out _)
               ? EditorHistoryAvailability.Available()
               : EditorHistoryAvailability.Unavailable("The running Animation parameter is unavailable.");
    }

    /// <inheritdoc/>
    protected override EditorHistoryResult Apply(
        EditorHistoryContext context,
        EditorHistoryChange change,
        EditorHistoryDirection direction
    ) {
        Entry entry = Decode(change);
        float value = direction == EditorHistoryDirection.Undo ? entry.before : entry.after;
        return entry.Set(edits, value)
               ? EditorHistoryResult.Success()
               : EditorHistoryResult.Failure("The running Animation parameter is unavailable.");
    }

    internal static bool TryRead(
        IAnimationControllerPlayer player,
        Guid parameter,
        bool isFloat,
        out float value
    ) {
        value = 0f;
        if (player is not IAnimationPlaybackParameters reader)
        {
            return false;
        }
        if (isFloat)
        {
            return reader.TryGetFloat(parameter, out value);
        }
        bool found = reader.TryGetBool(parameter, out bool flag);
        value = flag ? 1f : 0f;
        return found;
    }

    private static Entry Decode(EditorHistoryChange change)
    {
        Entry entry = JsonSerializer.Deserialize<Entry>(change.payload.ReadBytes());
        if (entry.scene == Guid.Empty || entry.component == Guid.Empty || entry.asset == Guid.Empty || entry.parameter == Guid.Empty
            || entry.playbackID == Guid.Empty || !float.IsFinite(entry.before) || !float.IsFinite(entry.after)
            || !entry.isFloat && (entry.before is not (0f or 1f) || entry.after is not (0f or 1f))
        ) {
            throw new InvalidOperationException("The Animation playback parameter history payload is invalid.");
        }
        return entry;
    }

    internal readonly record struct Entry(
        Guid scene,
        Guid component,
        Guid asset,
        Guid playbackID,
        Guid parameter,
        bool isFloat,
        float before,
        float after
    ) {
        internal bool Matches(GameComponent target)
            => target.gameObject.scene.identity.persistentID == scene
               && target is IAnimationControllerPlayer { controller: { isMissing: false } controller } player
               && controller.identity.persistentID == asset && player.playbackStatus.playbackID == playbackID;

        internal bool Set(
            SceneEdits edits,
            float value
        ) {
            Entry entry = this;
            return edits.AccessPlayComponent(component, Apply) is not null;

            bool Apply(GameComponent target)
                => entry.Matches(target) && target is IAnimationPlaybackParameters parameters
                   && (entry.isFloat
                       ? parameters.SetFloat(entry.parameter, value)
                       : parameters.SetBool(entry.parameter, value == 1f));
        }
    }
}
