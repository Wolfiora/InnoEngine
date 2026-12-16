using Inno.Core.Serialization;

namespace Inno.Audio;

/// <summary>
/// Stores the authored routing and initial controls for one mixer bus.
/// </summary>
public struct AudioMixerBusConfiguration
{
    /// <summary>
    /// Creates a bus routed to the master by default.
    /// </summary>
    public AudioMixerBusConfiguration() {}

    /// <summary>
    /// Gets or sets the stable identifier of this bus.
    /// </summary>
    [SerializableProperty]
    public string id { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the parent bus identifier.
    /// </summary>
    [SerializableProperty]
    public string parent { get; set; } = AudioBusID.master.value;

    /// <summary>
    /// Gets or sets the initial linear gain.
    /// </summary>
    [SerializableProperty]
    public float volume { get; set; } = 1f;

    /// <summary>
    /// Gets or sets whether output is initially silent.
    /// </summary>
    [SerializableProperty]
    public bool muted { get; set; }

    /// <summary>
    /// Gets or sets the processor chain in signal order.
    /// </summary>
    [SerializableProperty]
    public AudioMixerProcessorConfiguration[] processors { get; set; } = [];
}
