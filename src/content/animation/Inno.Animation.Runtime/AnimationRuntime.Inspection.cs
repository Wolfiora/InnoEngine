using System;

namespace Inno.Animation.Runtime;

public sealed partial class AnimationRuntime
{
    /// <summary>
    /// Inspects, edits or explicitly starts one controller playback on the session owner thread between frames.
    /// </summary>
    /// <param name="query">
    /// The exact destination, asset, optional logical playback and optional parameter change.
    /// </param>
    /// <param name="resolve">
    /// Resolves an exact persistent destination in this session, returning default when unavailable.
    /// </param>
    /// <param name="load">
    /// Loads the canonical controller when <see cref="AnimationControllerQuery.start"/> admits a new playback,
    /// or null when this host cannot start controllers.
    /// </param>
    /// <returns>
    /// The detached observation after any change, or null when the destination, asset, exact playback or change is rejected.
    /// A rejected change leaves playback unchanged.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// The session has retired.
    /// </exception>
    public AnimationControllerInspection? InspectController(
        AnimationControllerQuery query,
        Func<Guid, AnimationTarget> resolve,
        Func<Guid, AnimationAsset?>? load = null
    ) {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(resolve);
        ObjectDisposedException.ThrowIf(m_disposed, this);
        RefreshBindingGeneration();
        if (query.targetID == Guid.Empty || query.assetID == Guid.Empty)
        {
            return null;
        }
        AnimationTarget target = resolve(query.targetID);
        if (!target.isValid || target.persistentID != query.targetID)
        {
            return null;
        }
        if (!TryFindControllerPlayback(target, query, out AnimationPlaybackHandle handle))
        {
            if (!query.start || query.playbackID != Guid.Empty || load?.Invoke(query.assetID) is not { } controller
                || controller.identity.persistentID != query.assetID
            ) {
                return null;
            }
            handle = Play(controller, target);
        }
        if (query.hasChange && !Apply(handle, query.change))
        {
            return null;
        }
        Playback playback = m_playbacks[m_handles.Decode(handle).slot]!;
        AnimationControllerPlayback current = playback.controller!;
        AnimationControllerStatus status = current.status;
        return new AnimationControllerInspection
        {
            playbackID = playback.playbackID,
            assetID = playback.assetID,
            targetID = target.persistentID,
            state = status.state,
            stateSeconds = status.stateSeconds,
            destinationState = status.destinationState,
            transition = status.transition,
            transitionProgress = status.transitionProgress,
            isPaused = playback.state == AnimationPlaybackState.Paused,
            parameters = ReadParameters(playback),
            controller = current.Capture()
        };
    }

    private bool TryFindControllerPlayback(
        AnimationTarget target,
        AnimationControllerQuery query,
        out AnimationPlaybackHandle handle
    ) {
        if (query.playbackID == Guid.Empty)
        {
            return TryFindController(target, query.assetID, out handle);
        }
        return TryResolvePlayback(query.playbackID, out handle) && TryGetPlayback(handle, out Playback? playback)
               && playback.controller is not null && playback.assetID == query.assetID && playback.target.Equals(target);
    }

    private bool Apply(
        AnimationPlaybackHandle handle,
        AnimationParameter change
    ) {
        if (change.isTrigger)
        {
            return Trigger(handle, change.id);
        }
        return change.isFloat ? SetFloat(handle, change.id, change.defaultFloat) : SetBool(handle, change.id, change.defaultBool);
    }

    private static AnimationParameter[] ReadParameters(Playback playback)
    {
        AnimationControllerPlayback controller = playback.controller!;
        AnimationParameter[] parameters = [.. playback.parameters];
        foreach (ref AnimationParameter parameter in parameters.AsSpan())
        {
            if (parameter.isFloat && controller.TryGetFloat(parameter.id, out float value))
            {
                parameter.defaultFloat = value;
            }
            else if (!parameter.isFloat && controller.TryGetBool(parameter.id, out bool flag))
            {
                parameter.defaultBool = flag;
            }
        }
        return parameters;
    }
}
