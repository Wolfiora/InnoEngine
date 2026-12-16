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

    /// <summary>
    /// Gets whether the active Edit audio generation can accept an audition request.
    /// </summary>
    public bool canAudition => m_active && m_host.CanPlayPreview(m_session);

    /// <summary>
    /// Gets the current status of a saved mixer sent to the audition worker.
    /// </summary>
    public string? mixerAuditionStatus => (m_host as EditorAudioHost)?.audition?.mixerStatus;

    /// <summary>
    /// Tries to audition the selected mixer from its committed source.
    /// </summary>
    /// <param name="path">
    /// The selected mixer asset path.
    /// </param>
    /// <returns>
    /// True if Audio Runtime accepted the mixer.
    /// </returns>
    public bool AuditionMixer(AssetPath path)
        => canAudition && path.isValid
           && m_assets.TryGetInfo(path, out AssetInfo? info) && info is { status: AssetImportStatus.Imported }
           && m_assets.TryLoad(info.persistentID, out AudioMixerAsset? mixer) && mixer is { isMissing: false }
           && m_host.AuditionMixer(m_session, mixer);

    /// <summary>
    /// Retires the saved mixer audition when its Inspector selection closes.
    /// </summary>
    public void StopMixerAudition() => (m_host as EditorAudioHost)?.audition?.Revoke();

    /// <summary>
    /// Reads the current Editor mode's detached mixer state.
    /// </summary>
    /// <returns>
    /// Device and active bus control state, or null when Audio is inactive.
    /// </returns>
    public (AudioDeviceState device, AudioStatistics statistics, IReadOnlyList<AudioMixerBusState> buses)? CaptureMixerState()
        => m_active ? m_host.CaptureMixerState(m_session) : null;

    /// <summary>
    /// Opens a transient preview for the current committed import of an Inspector selection.
    /// </summary>
    /// <param name="path">
    /// The selected source path.
    /// </param>
    /// <returns>
    /// The visible interval's disposable preview, or null if there is no imported clip at the path.
    /// </returns>
    public AudioClipPreview? OpenClip(AssetPath path)
    {
        if (!m_active || !path.isValid || !m_assets.TryGetInfo(path, out AssetInfo? info)
            || info is not { status: AssetImportStatus.Imported }
            || !m_assets.TryGetAssetType(path, out Type? assetType) || assetType != typeof(AudioClipAsset)
            || !m_assets.TryLoad(info.persistentID, out AudioClipAsset? clip)
            || clip is not { isMissing: false, metadata: { } metadata }
        ) {
            return null;
        }

        m_preview?.Dispose();
        m_preview = new AudioClipPreview(m_assets, m_host, m_session, info, metadata);
        return m_preview;
    }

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
        (m_host as EditorAudioHost)?.audition?.Update();
        m_preview?.Update();
        if (m_preview is { isCurrent: false })
        {
            m_preview = null;
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_active = false;
        m_preview?.Dispose();
        m_preview = null;
        (m_host as EditorAudioHost)?.audition?.Revoke();
    }
}
