using System;
using System.Linq;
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
        return FindPlayer(entry) is { } player && TryRead(player, entry.parameter, entry.isFloat, out _)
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
        return FindPlayer(entry) is { } player && entry.Set(player, value)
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

    private AnimationLivePlayback? FindPlayer(Entry entry)
    {
        GameObject? target = documents.GetPlaySession()?.scenes.loadedScenes
            .FirstOrDefault(scene => scene.identity.persistentID == entry.scene)
            ?.GetObjects()
            .FirstOrDefault(owner => owner.identity.persistentID == entry.target);
        if (target is null || documents.FindPlayer(target, entry.asset) is not { } player)
        {
            return null;
        }
        return player.handle.runtimeGeneration == entry.generation && player.handle.value == entry.playback ? player : null;
    }

    private static Entry Decode(EditorHistoryChange change)
    {
        Entry entry = JsonSerializer.Deserialize<Entry>(change.payload.ReadBytes());
        if (entry.scene == Guid.Empty || entry.target == Guid.Empty || entry.asset == Guid.Empty || entry.parameter == Guid.Empty
            || entry.generation == 0 || entry.playback == 0
            || !float.IsFinite(entry.before) || !float.IsFinite(entry.after)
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
        uint generation,
        ulong playback,
        Guid parameter,
        bool isFloat,
        float before,
        float after
    ) {
        internal bool Set(
            IAnimationPlaybackParameters player,
            float value
        ) => isFloat ? player.SetFloat(parameter, value) : player.SetBool(parameter, value == 1f);
    }
}
