using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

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
    /// Gets stable channel names and accessors for a declared property.
    /// </summary>
    /// <param name="componentType">
    /// The concrete component type exposing the property.
    /// </param>
    /// <param name="property">
    /// The eligible serialized property.
    /// </param>
    /// <returns>
    /// The supported channels, or an empty dictionary.
    /// </returns>
    public abstract IReadOnlyDictionary<string, AnimationPropertyChannel> GetChannels(
        Type componentType,
        SerializationMemberMetadata property
    );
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
/// Reads the channel from the component and property.
/// </param>
/// <param name="write">
/// Updates the owning property while preserving the other channels.
/// </param>
public sealed record AnimationPropertyChannel(
    Type valueType,
    string label,
    Func<object, SerializationMemberMetadata, object?> read,
    Action<object, SerializationMemberMetadata, object?> write
);
