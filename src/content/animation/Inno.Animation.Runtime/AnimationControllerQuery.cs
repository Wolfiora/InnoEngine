using System;
using Inno.Core.Serialization;

namespace Inno.Animation.Runtime;

/// <summary>
/// Addresses one controller playback on an exact destination for host inspection, parameter edits or explicit start.
/// </summary>
/// <remarks>
/// Hosts that run Play in an isolated worker transfer this request as serialized data. It holds no live references.
/// </remarks>
[GenerateSerializationConverter]
public sealed class AnimationControllerQuery : ISerializable
{
    /// <summary>
    /// Gets or sets the persistent identity of the destination object.
    /// </summary>
    [SerializableProperty]
    public Guid targetID { get; set; }

    /// <summary>
    /// Gets or sets the persistent identity of the authored controller asset.
    /// </summary>
    [SerializableProperty]
    public Guid assetID { get; set; }

    /// <summary>
    /// Gets or sets the exact logical playback, or an empty identity to select the unique playback of the asset.
    /// </summary>
    [SerializableProperty]
    public Guid playbackID { get; set; }

    /// <summary>
    /// Gets or sets whether <see cref="change"/> carries a parameter value to apply before inspection.
    /// </summary>
    [SerializableProperty]
    public bool hasChange { get; set; }

    /// <summary>
    /// Gets or sets the parameter identity and kind with its new value in the default fields.
    /// A trigger is armed regardless of its value.
    /// </summary>
    [SerializableProperty]
    public AnimationParameter change { get; set; }

    /// <summary>
    /// Gets or sets whether to start the controller when the destination has no matching playback.
    /// </summary>
    [SerializableProperty]
    public bool start { get; set; }
}
