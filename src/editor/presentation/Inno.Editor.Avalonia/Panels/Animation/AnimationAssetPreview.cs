using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Inno.Animation;
using Inno.Editor.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed class AnimationAssetPreview : ContentControl, IDisposable
{
    private readonly AnimationPreviewControls m_previewControls = new();
    private readonly AnimationDocuments m_documents;
    private readonly AnimationAsset m_asset;
    private readonly Guid m_assetID;
    private readonly IEditorInteractionHost m_interactions;
    private readonly Func<DragEventArgs, Guid?> m_resolveDrag;
    private readonly AnimationPreviewPlayback m_playback;
    private readonly AnimationMotion? m_clip;
    private readonly List<TrackInspectorContent> m_tracks = [];
    private Button? m_transport;
    private IAnimationControllerPlayer? m_livePlayer;
    private bool m_simulating;

    internal AnimationAssetPreview(
        AnimationDocuments documents,
        AnimationAsset asset,
        Guid assetID,
        IEditorInteractionHost interactions,
        Func<DragEventArgs, Guid?> resolveDrag
    ) {
        m_documents = documents;
        m_asset = asset;
        m_assetID = assetID;
        m_interactions = interactions;
        m_resolveDrag = resolveDrag;
        m_playback = new AnimationPreviewPlayback(asset);
        m_clip = asset.TryGetState(asset.defaultState, out _) ? null : asset.motions.FirstOrDefault();
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        m_documents.trackEditorsChanged += ReleaseTracks;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        m_documents.trackEditorsChanged -= ReleaseTracks;
        ReleaseTracks();
    }

    internal void Advance(
        bool simulating,
        IAnimationControllerPlayer? player
    ) {
        if (simulating && m_playback.isPlaying)
        {
            m_playback.Stop();
        }
        else
        {
            m_playback.Advance();
        }
        m_simulating = simulating;
        if (m_transport is null)
        {
            m_transport = m_previewControls.PlaybackToggle(() => m_playback.isPlaying, m_playback.Play, m_playback.Stop);
            IEnumerable<AnimationMotion> motions = m_clip is { } clip ? [clip] : m_asset.motions;
            Control trackView = m_previewControls.CreateTracks(motions, m_documents.trackEditors, CreateTrack);
            Content = m_previewControls.CreateSection(m_transport, trackView);
        }
        m_transport.IsEnabled = !simulating && m_tracks.Count > 0;
        m_previewControls.UpdatePlaybackToggle(m_transport, m_playback.isPlaying);
        m_livePlayer = player;
        try
        {
            foreach (TrackInspectorContent track in m_tracks)
            {
                track.Advance();
            }
        }
        finally
        {
            m_livePlayer = null;
        }
    }

    private TrackInspectorContent CreateTrack(AnimationTrackEditor editor)
    {
        var track = new TrackInspectorContent(m_interactions, m_resolveDrag, content =>
        {
            _ = Inno.Assets.Assets.TryLoad(m_assetID, out AnimationAsset? canonical);
            editor.BuildSegmentPreview(content, canonical, () => Sample(editor.bindingID));
        });
        m_tracks.Add(track);
        return track;
    }

    private AnimationExtensionSegment Sample(string binding)
    {
        if (m_simulating)
        {
            return m_livePlayer?.TrySampleExtensionSegment(binding, out AnimationExtensionSegment segment) == true ? segment : default;
        }
        return m_clip is { } clip ? m_playback.SampleMotion(clip, binding) : m_playback.Sample(binding);
    }

    private void ReleaseTracks()
    {
        foreach (TrackInspectorContent track in m_tracks)
        {
            track.Dispose();
        }
        m_tracks.Clear();
        m_transport = null;
        Content = null;
    }
}
