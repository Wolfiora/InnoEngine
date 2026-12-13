using System;

namespace Inno.Audio;

/// <summary>
/// Identifies one processor parameter without imposing a processor-specific enum.
/// </summary>
public readonly record struct AudioParameterID
{
    /// <summary>
    /// Protocol value for the standard cutoff or center-frequency parameter in hertz.
    /// </summary>
    public const string FREQUENCY_ID = "inno.audio.parameter.frequency-hz";

    /// <summary>
    /// Protocol value for the standard filter quality-factor parameter.
    /// </summary>
    public const string QUALITY_ID = "inno.audio.parameter.quality";

    /// <summary>
    /// Protocol value for the standard equalizer gain parameter in decibels.
    /// </summary>
    public const string GAIN_DECIBELS_ID = "inno.audio.parameter.gain-db";

    /// <summary>
    /// Protocol value for the standard equalizer shelf-slope parameter.
    /// </summary>
    public const string SHELF_SLOPE_ID = "inno.audio.parameter.shelf-slope";

    /// <summary>
    /// Protocol value for the standard delay duration parameter in milliseconds.
    /// </summary>
    public const string DELAY_MILLISECONDS_ID = "inno.audio.parameter.delay-ms";

    /// <summary>
    /// Protocol value for the standard delay feedback decay factor.
    /// </summary>
    public const string DECAY_ID = "inno.audio.parameter.decay";

    /// <summary>
    /// Creates an open processor parameter.
    /// </summary>
    /// <param name="value">
    /// Stable parameter name within its processor protocol.
    /// </param>
    public AudioParameterID(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        this.value = value;
    }

    /// <summary>
    /// Gets the stable parameter protocol value.
    /// </summary>
    public string value { get; }

    /// <summary>
    /// Gets whether this identifier contains a usable protocol value.
    /// </summary>
    public bool isValid => !string.IsNullOrWhiteSpace(value);

    /// <summary>
    /// Formats the identifier for diagnostics and persistence.
    /// </summary>
    /// <returns>
    /// The stable protocol value.
    /// </returns>
    public override string ToString() => value;
}
