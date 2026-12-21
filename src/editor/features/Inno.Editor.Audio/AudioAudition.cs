using System;
using Inno.Assets;
using Inno.Audio;

namespace Inno.Editor.Audio;

/// <summary>
/// Owns playback requested by one Inspector view.
/// </summary>
public sealed class AudioAudition : IDisposable
{
    private AudioInspectionModule? m_audio;

    internal AudioAudition(AudioInspectionModule audio)
    {
        m_audio = audio;
    }

    /// <summary>
    /// Gets the clip currently owned by this view.
    /// </summary>
    public AssetPath? path => m_audio?.GetClip(this)?.path;

    /// <summary>
    /// Gets the current voice state.
    /// </summary>
    public AudioPlaybackState state => m_audio?.GetClip(this)?.state ?? AudioPlaybackState.Invalid;

    /// <summary>
    /// Gets the reason the current clip cannot play.
    /// </summary>
    public string? blocker => m_audio?.GetClip(this)?.playbackBlocker;

    /// <summary>
    /// Plays a committed clip.
    /// </summary>
    /// <param name="path">
    /// Imported clip path.
    /// </param>
    /// <returns>
    /// True if playback started.
    /// </returns>
    public bool Play(AssetPath path) => m_audio?.Play(this, path, false) == true;

    /// <summary>
    /// Applies a committed mixer for this audition.
    /// </summary>
    /// <param name="path">
    /// Imported mixer path.
    /// </param>
    /// <returns>
    /// True when the mixer was accepted.
    /// </returns>
    public bool ApplyMixer(AssetPath path) => m_audio?.Play(this, path, true) == true;

    /// <summary>
    /// Stops this view's audition.
    /// </summary>
    public void Stop() => m_audio?.Stop(this);

    /// <inheritdoc/>
    public void Dispose()
    {
        Stop();
        m_audio = null;
    }
}
