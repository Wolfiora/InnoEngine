using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Audio;

/// <summary>
/// Stores one ordered authored instance of an audio processor.
/// </summary>
public sealed class AudioMixerProcessorConfiguration : ISerializable
{
    /// <summary>
    /// Gets or sets the stable processor protocol identifier.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets numeric settings keyed by the processor's stable parameter identifiers.
    /// </summary>
    [SerializableProperty]
    public Dictionary<string, float> parameters
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = new Dictionary<string, float>(value, StringComparer.Ordinal);
        }
    } = new(StringComparer.Ordinal);
}
