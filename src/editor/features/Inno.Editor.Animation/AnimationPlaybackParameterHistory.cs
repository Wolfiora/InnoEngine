using System;
using System.Text.Json;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Animation;

[EditorHistoryHandler(KIND)]
internal sealed class AnimationPlaybackParameterHistory(AnimationDocuments documents) : EditorHistoryHandler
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
        return FindTarget(entry) is { } target && documents.FindPlayer(target, entry.asset, entry.playbackID) is { } player
               && TryRead(player, entry.parameter, entry.isFloat, out _)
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
        return FindTarget(entry) is { } target && entry.Set(documents, target, value)
               ? EditorHistoryResult.Success()
               : EditorHistoryResult.Failure("The running Animation parameter is unavailable.");
    }

    internal static bool TryRead(
        IAnimationPlaybackParameters player,
        Guid parameter,
        bool isFloat,
        out float value
    ) {
        value = 0f;
        if (isFloat)
        {
            return player.TryGetFloat(parameter, out value);
        }
        bool found = player.TryGetBool(parameter, out bool flag);
        value = flag ? 1f : 0f;
        return found;
    }

    private GameObject? FindTarget(Entry entry) => documents.FindPlayObject(entry.scene, entry.target);

    private static Entry Decode(EditorHistoryChange change)
    {
        Entry entry = JsonSerializer.Deserialize<Entry>(change.payload.ReadBytes());
        if (entry.scene == Guid.Empty || entry.target == Guid.Empty || entry.asset == Guid.Empty || entry.parameter == Guid.Empty
            || entry.playbackID == Guid.Empty || !float.IsFinite(entry.before) || !float.IsFinite(entry.after)
            || !entry.isFloat && (entry.before is not (0f or 1f) || entry.after is not (0f or 1f))
        ) {
            throw new InvalidOperationException("The Animation playback parameter history payload is invalid.");
        }
        return entry;
    }

    internal readonly record struct Entry(
        Guid scene,
        Guid target,
        Guid asset,
        Guid playbackID,
        Guid parameter,
        bool isFloat,
        float before,
        float after
    ) {
        internal bool Set(
            AnimationDocuments documents,
            GameObject target,
            float value
        ) => documents.SetPlaybackParameter(
            target,
            asset,
            playbackID,
            new AnimationParameter { id = parameter, isFloat = isFloat, defaultFloat = isFloat ? value : 0f, defaultBool = value == 1f }
        ) is not null;
    }
}
