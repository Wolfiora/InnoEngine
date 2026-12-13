using System;
using Inno.Core.Serialization;

namespace Inno.Animation.Runtime;

/// <summary>
/// Detached observation of one controller playback for Editor and diagnostic hosts.
/// </summary>
[GenerateSerializationConverter]
public sealed class AnimationControllerInspection : ISerializable
{
    /// <summary>
    /// Gets or sets the logical playback identity preserved across checkpoint handoffs.
    /// </summary>
    [SerializableProperty]
    public Guid playbackID { get; set; }

    /// <summary>
    /// Gets or sets the persistent identity of the authored controller asset.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// Gets or sets the persistent identity of the destination object.
    /// </summary>
    [SerializableProperty]
    public Guid targetID { get; set; }

    /// <summary>
    /// Gets or sets the active source state.
    /// </summary>
    [SerializableProperty]
    public Guid state { get; set; }

    /// <summary>
    /// Gets or sets the playback time in the source state after its speed is applied.
    /// </summary>
    [SerializableProperty]
    public double stateSeconds { get; set; }

    /// <summary>
    /// Gets or sets the destination of the active transition, or an empty identity between transitions.
    /// </summary>
    [SerializableProperty]
    public Guid destinationState { get; set; }

    /// <summary>
    /// Gets or sets the active transition, or an empty identity between transitions.
    /// </summary>
    [SerializableProperty]
    public Guid transition { get; set; }

    /// <summary>
    /// Gets or sets the normalized elapsed time of the active transition.
    /// </summary>
    [SerializableProperty]
    public float transitionProgress { get; set; }

    /// <summary>
    /// Gets or sets whether the playback is paused.
    /// </summary>
    [SerializableProperty]
    public bool isPaused { get; set; }

    /// <summary>
    /// Gets or sets the captured parameter definitions whose default fields hold the current values.
    /// Triggers keep their authored definition because only transitions observe whether they are armed.
    /// </summary>
    [SerializableProperty]
    public AnimationParameter[] parameters { get; set; } = [];

    /// <summary>
    /// Gets or sets the controller clocks and values for detached sampling against the same controller definition.
    /// </summary>
    [SerializableProperty]
    public AnimationPlaybackSnapshot controller { get; set; }

    /// <summary>
    /// Gets the observed state and transition progress.
    /// </summary>
    public AnimationControllerStatus status => new(state, stateSeconds, destinationState, transition, transitionProgress);
}
