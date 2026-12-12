using System;
using Inno.Core.Serialization;

namespace Inno.Animation;

/// <summary>
/// Identifies a held extension value for an authored frame.
/// </summary>
[GenerateSerializationConverter]
public sealed class AnimationExtensionKey : ISerializable
{
    /// <summary>
    /// Gets or sets the stable key identity used during timeline edits.
    /// </summary>
    [SerializableProperty]
    public Guid id { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Gets or sets the zero-based frame of the key.
    /// </summary>
    [SerializableProperty]
    public int frame { get; set; }

    /// <summary>
    /// Gets or sets the captured extension value, or null to clear the binding explicitly.
    /// </summary>
    [SerializableProperty]
    public AnimationExtensionValue? value { get; set; }

    /// <summary>
    /// Gets or sets the provider-defined transition to the following key. Null holds this key.
    /// </summary>
    [SerializableProperty]
    public string? outgoingTransitionID { get; set; }

    /// <summary>
    /// Gets or sets the progression of the provider-defined transition. Null holds this key.
    /// </summary>
    [SerializableProperty]
    public AnimationBezierCurve? outgoingCurve { get; set; }
}
