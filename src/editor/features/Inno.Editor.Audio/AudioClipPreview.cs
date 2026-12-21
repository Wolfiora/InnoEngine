using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Runtime;

namespace Inno.Editor.Audio;

/// <summary>
/// Owns transient playback for the visible interval of one committed audio clip.
/// </summary>
/// <remarks>
/// Use this lease on the Editor owner thread. Disposing it releases only its own preview voice.
/// </remarks>
internal sealed class AudioClipPreview : IDisposable
{
    private readonly AssetPipeline m_assets;
    private readonly IEditorAudioHost m_host;
    private readonly RuntimeSession m_session;
    private readonly AssetInfo m_import;
    private AudioVoiceHandle m_voice;
    private Guid m_workerLease;
    private long m_checkedRevision;
    private bool m_disposed;

    internal AudioClipPreview(
        AssetPipeline assets,
        IEditorAudioHost host,
        RuntimeSession session,
        AssetInfo import,
        AudioClipMetadata metadata
    ) {
        m_assets = assets;
        m_host = host;
        m_session = session;
        m_import = import;
        m_checkedRevision = assets.revision;
        this.metadata = metadata;
    }

    /// <summary>
    /// Gets the detached metadata of the import being previewed.
    /// </summary>
    public AudioClipMetadata metadata { get; }

    /// <summary>
    /// Gets the reason the current Edit generation cannot start this preview, or null when it can try.
    /// </summary>
    public string? playbackBlocker
    {
        get
        {
            if (m_disposed) return "The selected import is no longer current.";
            if (!m_host.CanPlayPreview(m_session)) return "Preview is unavailable in the current Editor session.";
            return audition is { } worker
                   ? worker.GetBlocker(m_import.persistentID)
                   : m_host.GetPreviewBlocker(m_session, metadata);
        }
    }

    /// <summary>
    /// Gets whether this visible interval still represents the current committed import.
    /// </summary>
    public bool isCurrent => !m_disposed;

    /// <summary>
    /// Gets the runtime playback state for the voice owned by this interval, if any.
    /// </summary>
    public AudioPlaybackState state
        => audition is { } worker
           ? worker.GetState(m_workerLease)
           : m_host.GetPreviewState(m_session, m_voice);

    /// <summary>
    /// Starts playback from the selected clip's committed import.
    /// </summary>
    /// <returns>
    /// True if the audio host admitted a preview voice.
    /// </returns>
    public bool Play()
    {
        Update();
        if (playbackBlocker is not null || !m_assets.TryLoad(m_import.persistentID, out AudioClipAsset? clip)
            || clip is not { isMissing: false }
        ) {
            return false;
        }
        if (audition is { } worker)
        {
            m_host.ReleaseLocalPreview();
            m_workerLease = worker.Play(clip);
            return m_workerLease != Guid.Empty;
        }
        m_voice = m_host.PlayPreview(m_session, clip);
        return m_voice.isValid;
    }

    /// <summary>
    /// Stops playback without ending the visible interval.
    /// </summary>
    public void Stop()
    {
        audition?.Stop(m_workerLease);
        m_workerLease = Guid.Empty;
        _ = m_host.StopPreview(m_session, m_voice);
        m_voice = default;
    }

    /// <summary>
    /// Stops playback and invalidates the visible interval.
    /// </summary>
    public void Dispose()
    {
        if (!m_disposed)
        {
            Stop();
            m_disposed = true;
        }
    }

    internal AssetPath path => m_import.assetPath;

    internal bool canControl => audition is null && m_host.GetPreviewTransport(m_session, m_voice) is not null;

    internal bool Pause() => m_host.GetPreviewTransport(m_session, m_voice)?.Pause(m_voice) == true;

    internal bool Resume() => m_host.GetPreviewTransport(m_session, m_voice)?.Resume(m_voice) == true;

    internal bool Seek(double seconds)
        => double.IsFinite(seconds) && seconds >= 0 && seconds <= metadata.duration.TotalSeconds
           && m_host.GetPreviewTransport(m_session, m_voice)?.Seek(m_voice, TimeSpan.FromSeconds(seconds)) == true;

    internal void Update()
    {
        long revision = m_assets.revision;
        if (m_disposed || revision == m_checkedRevision)
        {
            return;
        }
        if (!m_assets.TryGetInfo(m_import.assetPath, out AssetInfo? info)
            || info is not { status: AssetImportStatus.Imported }
            || info.persistentID != m_import.persistentID
            || info.artifactKey != m_import.artifactKey
        ) {
            Dispose();
        }
        m_checkedRevision = revision;
    }

    private IEditorAudioAudition? audition => metadata.requiresStreamDecoder ? m_host.audition : null;
}
