using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Core.Events;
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
    private Guid? m_client;
    private Guid? m_mixerClient;
    private EventHub? m_events;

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

    internal AudioClipPreview? current => m_preview;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        if (!context.services.TryGet(out IEditorAudioHost? host)) return;
        m_assets = context.services.Get<AssetPipeline>();
        m_session = context.services.Get<RuntimeSession>();
        m_host = host;
        m_events = context.services.Get<IEditorInteractionHost>().events.CreateHub();
        m_events.Listen<EditorActionClientRetiringEvent>(message =>
        {
            if (m_client == message.clientID) ReleaseClip();
            if (m_mixerClient == message.clientID) StopMixerAudition();
        });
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
        }
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_active = false;
        m_events?.Dispose();
        m_events = null;
        ReleaseClip();
        if (m_mixerClient is not null) StopMixerAudition();
        m_host?.audition?.Revoke();
    }

    internal EditorActionResult StopClip(Guid client)
    {
        if (m_client != client)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "This client does not own the preview.");
        }
        ReleaseClip();
        return EditorActionResult.Success();
    }

    internal EditorActionResult Start(
        Guid client,
        AssetPath path,
        bool mixer
    ) {
        if (client == Guid.Empty)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Use a persistent action client for an audition.");
        }
        if (m_client is { } clipOwner && clipOwner != client || m_mixerClient is { } mixerOwner && mixerOwner != client)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Another client owns the audition.");
        }
        if (mixer)
        {
            if (!AuditionMixer(path))
            {
                return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The saved mixer could not be auditioned.");
            }
            m_mixerClient = client;
            return EditorActionResult.Success();
        }
        AudioClipPreview? clip = m_preview is { isCurrent: true } existing && existing.path == path ? existing : OpenClip(path);
        if (clip is null || !clip.Play())
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, clip?.playbackBlocker ?? "The clip could not start.");
        }
        m_client = client;
        return EditorActionResult.Success();
    }

    internal EditorActionResult Control(
        Guid client,
        Func<AudioClipPreview, bool> control
    ) {
        if (m_client != client || m_preview is not { isCurrent: true } preview)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "No current preview belongs to this client.");
        }
        return control(preview)
               ? EditorActionResult.Success()
               : EditorActionResult.Failure(EditorActionStatus.Unavailable, "The voice or decoder cannot perform this operation.");
    }

    internal EditorActionResult StopMixer(Guid client)
    {
        if (m_mixerClient != client)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "This client does not own the mixer.");
        }
        StopMixerAudition();
        return EditorActionResult.Success();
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

    /// <summary>
    /// Retires the saved mixer audition when its Inspector selection closes.
    /// </summary>
    private void StopMixerAudition()
    {
        m_host?.StopMixerAudition(m_session);
        m_mixerClient = null;
    }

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
        m_client = null;
    }
}
