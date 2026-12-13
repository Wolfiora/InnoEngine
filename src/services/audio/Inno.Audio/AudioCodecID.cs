using System;

namespace Inno.Audio;

/// <summary>
/// Identifies encoded audio data without constraining codec providers to a closed enum.
/// </summary>
public readonly record struct AudioCodecID
{
    /// <summary>
    /// Protocol value for the standard Waveform Audio codec.
    /// </summary>
    public const string WAV_ID = "audio/wav";

    /// <summary>
    /// Protocol value for the standard Free Lossless Audio Codec identifier.
    /// </summary>
    public const string FLAC_ID = "audio/flac";

    /// <summary>
    /// Protocol value for the standard MPEG Layer III codec.
    /// </summary>
    public const string MP3_ID = "audio/mpeg";

    /// <summary>
    /// Creates an open codec.
    /// </summary>
    /// <param name="value">
    /// Globally stable codec protocol value.
    /// </param>
    public AudioCodecID(string value)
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
