using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Editor.Interactions;
using Inno.Runtime;

namespace Inno.Editor.Audio;

/// <summary>
/// Connects audio inspection to committed authoring assets and the current Editor audio generation.
/// </summary>
[EditorModule("audio.inspection")]
public sealed class AudioInspectionModule : EditorModule
{
    private AssetPipeline m_assets = null!;
    private IEditorAudioHost m_host = null!;
    private RuntimeSession m_session = null!;
    private AudioClipPreview? m_preview;
    private bool m_active;
    private AudioAudition? m_owner;
    private bool m_mixerActive;

    /// <summary>
    /// Gets whether the active Edit audio generation can accept an audition request.
    /// </summary>
    public bool canAudition => m_active && m_host.CanPlayPreview(m_session);

    /// <summary>
    /// Gets the current status of a saved mixer sent to the audition worker.
    /// </summary>
    public string? mixerAuditionStatus => m_host?.audition?.mixerStatus;

    /// <summary>
    /// Reads the current Editor mode's detached mixer state.
    /// </summary>
    /// <returns>
    /// Device and active bus control state, or null when Audio is inactive.
    /// </returns>
    public (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? CaptureMixerState()
        => m_active ? m_host.CaptureMixerState(m_session) : null;

    /// <summary>
    /// Creates a view that releases only its own clip and mixer when closed.
    /// </summary>
    /// <returns>
    /// An independent Inspector audition.
    /// </returns>
    public AudioAudition CreateAudition() => new(this);

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        if (!context.services.TryGet(out IEditorAudioHost? host)) return;
        m_assets = context.services.Get<AssetPipeline>();
        m_session = context.services.Get<RuntimeSession>();
        m_host = host;
        m_active = true;
    }

    /// <inheritdoc/>
    protected override void OnUpdate(EditorContext context)
    {
        m_host?.audition?.Update();
        m_preview?.Update();
        if (m_preview is { isCurrent: false } or { state: AudioPlaybackState.Invalid or AudioPlaybackState.Completed })
        {
            ReleaseClip();
            if (!m_mixerActive) m_owner = null;
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_active = false;
        if (m_owner is not null) Stop(m_owner);
        m_host?.audition?.Revoke();
    }

    internal AudioClipPreview? GetClip(AudioAudition owner) => m_owner == owner ? m_preview : null;

    internal bool Play(
        AudioAudition owner,
        AssetPath path,
        bool mixer
    ) {
        if (!canAudition || m_owner is not null && m_owner != owner) return false;
        if (mixer)
        {
            if (!AuditionMixer(path)) return false;
            m_mixerActive = true;
        }
        else
        {
            AudioClipPreview? clip = m_preview is { isCurrent: true } current && current.path == path ? current : OpenClip(path);
            if (clip is null) return false;
            if (!clip.Play())
            {
                ReleaseClip();
                if (!m_mixerActive) m_owner = null;
                return false;
            }
        }
        m_owner = owner;
        return true;
    }

    internal void Stop(AudioAudition owner)
    {
        if (m_owner != owner) return;
        ReleaseClip();
        if (m_mixerActive)
        {
            m_host.StopMixerAudition(m_session);
            m_mixerActive = false;
        }
        m_owner = null;
    }

    /// <summary>
    /// Tries to audition the selected mixer from its committed source.
    /// </summary>
    /// <param name="path">
    /// The selected mixer asset path.
    /// </param>
    /// <returns>
    /// True if Audio Runtime accepted the mixer.
    /// </returns>
    private bool AuditionMixer(AssetPath path)
        => canAudition && path.isValid
           && m_assets.TryGetInfo(path, out AssetInfo? info) && info is { status: AssetImportStatus.Imported }
           && m_assets.TryLoad(info.persistentID, out AudioMixerAsset? mixer) && mixer is { isMissing: false }
           && m_host.AuditionMixer(m_session, mixer);

    private AudioClipPreview? OpenClip(AssetPath path)
    {
        if (!m_active || !path.isValid || !m_assets.TryGetInfo(path, out AssetInfo? info)
            || info is not { status: AssetImportStatus.Imported }
            || !m_assets.TryGetAssetType(path, out Type? assetType) || assetType != typeof(AudioClipAsset)
            || !m_assets.TryLoad(info.persistentID, out AudioClipAsset? clip)
            || clip is not { isMissing: false, metadata: { } metadata }
        ) {
            return null;
        }

        ReleaseClip();
        m_preview = new AudioClipPreview(m_assets, m_host, m_session, info, metadata);
        return m_preview;
    }

    private void ReleaseClip()
    {
        m_preview?.Dispose();
        m_preview = null;
        if (!m_mixerActive) m_owner = null;
    }
}
