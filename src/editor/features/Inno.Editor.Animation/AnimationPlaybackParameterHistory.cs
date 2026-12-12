using System;
using System.Linq;
using System.Text.Json;
using Inno.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Animation;

[EditorHistoryHandler(KIND)]
internal sealed class AnimationPlaybackParameterHistory(IEditorSceneWorkspace workspace) : EditorHistoryHandler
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

    private IAnimationControllerPlayer? FindPlayer(Entry entry)
        => workspace.canPersist
           ? null
           : workspace.scenes
               .FirstOrDefault(scene => scene.identity.persistentID == entry.scene)
               ?.GetObjects()
               .SelectMany(static owner => owner.GetComponents())
               .FirstOrDefault(component => (
                   !component.isDestroyed && component.identity.persistentID == entry.component
                   && component is IAnimationControllerPlayer { controller: { isMissing: false } controller }
                   && controller.identity.persistentID == entry.asset
               )) as IAnimationControllerPlayer;

    private static Entry Decode(EditorHistoryChange change)
    {
        Entry entry = JsonSerializer.Deserialize<Entry>(change.payload.ReadBytes());
        if (entry.scene == Guid.Empty || entry.component == Guid.Empty || entry.asset == Guid.Empty || entry.parameter == Guid.Empty
            || !float.IsFinite(entry.before) || !float.IsFinite(entry.after)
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
        Guid parameter,
        bool isFloat,
        float before,
        float after
    ) {
        internal bool Set(
            IAnimationControllerPlayer player,
            float value
        ) => player is IAnimationPlaybackParameters parameters
             && (isFloat ? parameters.SetFloat(parameter, value) : parameters.SetBool(parameter, value == 1f));
    }
}
