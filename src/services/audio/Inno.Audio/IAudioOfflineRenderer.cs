using System;

namespace Inno.Audio;

/// <summary>
/// Renders interleaved samples from an audio device configured without hardware output.
/// </summary>
public interface IAudioOfflineRenderer
{
    /// <summary>
    /// Renders the active audio graph into a caller-owned sample buffer.
    /// </summary>
    /// <param name="samples">
    /// A writable buffer containing a whole number of audio frames.
    /// </param>
    void RenderOffline(Span<float> samples);
}
