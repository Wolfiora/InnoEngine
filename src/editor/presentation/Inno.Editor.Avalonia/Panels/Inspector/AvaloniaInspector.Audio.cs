using System;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Layout;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Audio;
using Inno.Editor.Audio;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaInspector
{
    private AudioClipPreviewControls? m_audioClipPreview;
    private (AssetPipeline assets, AssetPath path, long revision)? m_unavailableAudioClip;
    private AudioMixerControls? m_audioMixer;

    private void TryAddAudioClipPreview(
        AssetPath path,
        AssetPipeline assets
    ) {
        if (!IsInspectorVisible() || !m_interactions.TryGetModule(out AudioInspectionModule? audio)
            || audio is null
        ) {
            return;
        }
        long revision = assets.revision;
        if (!assets.TryGetInfo(path, out AssetInfo? info) || info is not { status: AssetImportStatus.Imported }
            || !assets.TryLoad(info.persistentID, out AudioClipAsset? clip)
            || clip is not { isMissing: false, metadata: { } metadata }
        ) {
            m_unavailableAudioClip = (assets, path, revision);
            return;
        }
        m_audioClipPreview = new AudioClipPreviewControls(metadata, assets, info, audio, m_enqueue);
        m_inspectorProperties.Children.Add(m_audioClipPreview);
    }

    private void AdvanceAudioClipPreview()
    {
        if (m_audioClipPreview is { isCurrent: false })
        {
            m_requestRefresh();
            return;
        }
        m_audioClipPreview?.Refresh();
        if (m_unavailableAudioClip is not { } pending || pending.assets.revision == pending.revision)
        {
            return;
        }
        m_unavailableAudioClip = (pending.assets, pending.path, pending.assets.revision);
        if (pending.assets.TryGetInfo(pending.path, out AssetInfo? info) && info is { status: AssetImportStatus.Imported })
        {
            m_requestRefresh();
        }
    }

    private void TryAddAudioMixer(
        AssetPath path,
        Type? assetType
    ) {
        if (assetType == typeof(AudioMixerAsset) && IsInspectorVisible()
            && m_interactions.TryGetModule(out AudioInspectionModule? audio) && audio is not null
        ) {
            m_audioMixer = new AudioMixerControls(audio, path, m_enqueue);
            m_inspectorProperties.Children.Add(AvaloniaInspectorControls.CreateInspectorSection("Runtime Mixer", m_audioMixer));
        }
    }

    private sealed class AudioClipPreviewControls : StackPanel
    {
        private readonly AssetPipeline m_assets;
        private readonly AssetInfo m_info;
        private readonly AudioInspectionModule m_audio;
        private readonly AudioAudition m_audition;
        private readonly Button m_play = new() { Content = "Play Preview" };
        private readonly Button m_stop = new() { Content = "Stop Preview" };
        private readonly TextBlock m_status = new();
        private bool m_released;
        private bool m_startRejected;

        internal AudioClipPreviewControls(
            AudioClipMetadata metadata,
            AssetPipeline assets,
            AssetInfo info,
            AudioInspectionModule audio,
            Action<Action> enqueue
        ) {
            m_assets = assets;
            m_info = info;
            m_audio = audio;
            m_audition = audio.CreateAudition();
            Classes.Add("inspector-fields");
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            controls.Children.Add(m_play);
            controls.Children.Add(m_stop);
            Children.Add(new TextBlock
            {
                Text = $"{metadata.codec} · {metadata.sampleRate:N0} Hz · {metadata.channels} ch · {metadata.duration:g}"
            });
            Children.Add(controls);
            Children.Add(m_status);
            m_play.Click += (
                _,
                _
            ) => enqueue(() =>
            {
                if (!isCurrent) return;
                m_startRejected = !m_audition.Play(info.assetPath);
            });
            m_stop.Click += (
                _,
                _
            ) => enqueue(() =>
            {
                if (isCurrent) m_audition.Stop();
            });
            Refresh();
        }

        internal bool isCurrent
            => !m_released && m_assets.TryGetInfo(m_info.assetPath, out AssetInfo? info)
               && info is { status: AssetImportStatus.Imported }
               && info.persistentID == m_info.persistentID && info.artifactKey == m_info.artifactKey;

        internal void Refresh()
        {
            AudioPlaybackState state = m_audition.state;
            string? blocker = m_audio.canAudition ? m_audition.blocker : "Preview is unavailable.";
            m_play.IsEnabled = blocker is null;
            m_stop.IsEnabled = state is AudioPlaybackState.Preparing or AudioPlaybackState.Scheduled
                               or AudioPlaybackState.Playing or AudioPlaybackState.Paused;
            m_status.Text = state switch
            {
                AudioPlaybackState.Preparing => "Preparing preview…",
                AudioPlaybackState.Playing => "Preview playing",
                AudioPlaybackState.Paused => "Preview paused",
                AudioPlaybackState.Completed => "Preview ended",
                _ when blocker is not null => blocker,
                _ when m_startRejected => "Preview could not start. See Diagnostics for details.",
                _ => string.Empty
            };
            m_status.IsVisible = m_status.Text.Length > 0;
        }

        internal void Release()
        {
            m_released = true;
            m_audition.Dispose();
        }
    }

    private sealed class AudioMixerControls : StackPanel
    {
        private readonly AudioInspectionModule m_audio;
        private readonly AudioAudition m_audition;
        private readonly Button m_apply = new() { Content = "Audition Saved Mixer" };
        private readonly TextBlock m_status = new();
        private readonly TextBlock m_buses = new();
        private long m_lastRefresh;
        private bool m_auditioning;
        private bool m_released;

        internal AudioMixerControls(
            AudioInspectionModule audio,
            AssetPath path,
            Action<Action> enqueue
        ) {
            m_audio = audio;
            m_audition = audio.CreateAudition();
            Classes.Add("inspector-fields");
            Children.Add(m_apply);
            Children.Add(m_status);
            Children.Add(m_buses);
            m_apply.Click += (
                _,
                _
            ) => enqueue(() =>
            {
                if (!m_released && IsEffectivelyVisible)
                {
                    bool accepted = m_audition.ApplyMixer(path);
                    m_auditioning |= accepted;
                    m_status.Text = accepted
                                    ? m_audio.mixerAuditionStatus ?? "Saved mixer is active in Edit Mode."
                                    : "Could not audition the saved mixer. Check import state and Diagnostics.";
                    m_lastRefresh = 0;
                }
            });
            Refresh();
        }

        internal void Refresh()
        {
            m_apply.IsEnabled = m_audio.canAudition;
            if (m_lastRefresh != 0 && Stopwatch.GetElapsedTime(m_lastRefresh) < TimeSpan.FromMilliseconds(250))
            {
                return;
            }
            m_lastRefresh = Stopwatch.GetTimestamp();
            if (m_auditioning)
            {
                m_status.Text = m_audio.mixerAuditionStatus ?? string.Empty;
            }
            if (m_audio.CaptureMixerState() is not { } snapshot)
            {
                m_buses.Text = "Audio is unavailable.";
                return;
            }
            m_buses.Text = string.Join(
                Environment.NewLine,
                [
                    $"Device · {snapshot.device}",
                    $"{snapshot.statistics.activeVoices} active voices · "
                    + $"{snapshot.statistics.processorUnderrunFrames} effect underrun frames",
                    .. snapshot.buses.Select(static bus => (
                        $"{bus.id} · gain {bus.volume:G4}"
                        + (bus.muted ? " · muted" : string.Empty)
                        + (bus.paused ? " · paused" : string.Empty)
                    ))
                ]
            );
        }

        internal void Release()
        {
            m_released = true;
            m_audition.Dispose();
        }
    }
}
