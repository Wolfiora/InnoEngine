using System;

namespace Inno.Audio;

/// <summary>
/// Identifies an audio processor implementation without imposing a closed effect catalog.
/// </summary>
public readonly record struct AudioProcessorID
{
    /// <summary>
    /// Protocol value for the standard low-pass filter processor.
    /// </summary>
    public const string LOW_PASS_ID = "inno.audio.processor.low-pass";

    /// <summary>
    /// Protocol value for the standard high-pass filter processor.
    /// </summary>
    public const string HIGH_PASS_ID = "inno.audio.processor.high-pass";

    /// <summary>
    /// Protocol value for the standard band-pass filter processor.
    /// </summary>
    public const string BAND_PASS_ID = "inno.audio.processor.band-pass";

    /// <summary>
    /// Protocol value for the standard notch filter processor.
    /// </summary>
    public const string NOTCH_ID = "inno.audio.processor.notch";

    /// <summary>
    /// Protocol value for the standard peak equalizer processor.
    /// </summary>
    public const string PEAK_ID = "inno.audio.processor.peak";

    /// <summary>
    /// Protocol value for the standard low-shelf equalizer processor.
    /// </summary>
    public const string LOW_SHELF_ID = "inno.audio.processor.low-shelf";

    /// <summary>
    /// Protocol value for the standard high-shelf equalizer processor.
    /// </summary>
    public const string HIGH_SHELF_ID = "inno.audio.processor.high-shelf";

    /// <summary>
    /// Protocol value for the standard delay processor.
    /// </summary>
    public const string DELAY_ID = "inno.audio.processor.delay";

    /// <summary>
    /// Creates an open processor.
    /// </summary>
    /// <param name="value">
    /// Globally stable processor protocol value.
    /// </param>
    public AudioProcessorID(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        this.value = value;
    }

    /// <summary>
    /// Gets the globally stable protocol value.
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
