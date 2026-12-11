using System;
using System.Collections.Generic;

namespace Inno.Runtime;

/// <summary>
/// Supplies independently animatable channels for a serialized value type. Concrete providers use
/// a stable type identity and a parameterless constructor.
/// </summary>
public abstract class AnimationPropertyChannels
{
    /// <summary>
    /// Gets the declared type that owns these channels.
    /// </summary>
    public abstract Type valueType { get; }

    /// <summary>
    /// Gets stable channel names and their accessors.
    /// </summary>
    public abstract IReadOnlyDictionary<string, AnimationPropertyChannel> channels { get; }
}

/// <summary>
/// Describes a single independently writable part of a property value.
/// </summary>
/// <param name="valueType">
/// The type stored in each key on this channel.
/// </param>
/// <param name="label">
/// The name shown in the editor.
/// </param>
/// <param name="read">
/// Reads the channel from the owning property value.
/// </param>
/// <param name="replace">
/// Returns the property value with only this channel replaced.
/// </param>
public sealed record AnimationPropertyChannel(
    Type valueType,
    string label,
    Func<object?, object?> read,
    Func<object?, object?, object?> replace
);
