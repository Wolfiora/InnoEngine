using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

public sealed partial class AnimationDocuments
{
    /// <summary>
    /// Creates a transport for a draft or imported animation. Dispose it when its view closes.
    /// </summary>
    /// <param name="assetID">
    /// Persistent animation identity.
    /// </param>
    /// <param name="motionID">
    /// Clip or blend tree, or empty for the controller.
    /// </param>
    /// <param name="speed">
    /// Blend tree preview speed.
    /// </param>
    /// <returns>
    /// A handle that sends the same requests as other editor clients.
    /// </returns>
    public AnimationPreview CreatePreview(
        Guid assetID,
        Guid motionID = default,
        float speed = 1f
    ) => new(this, m_actions, new AnimationPreviewStart
    {
        assetID = assetID,
        motionID = motionID,
        speed = speed,
        revision = IsOpen(assetID) ? GetRevision(assetID) : Guid.Empty
    });

    internal EditorActionResult StartPreview(
        Guid client,
        AnimationPreviewStart start
    ) {
        if (client == Guid.Empty || !float.IsFinite(start.speed))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Playback requires a client and finite speed.");
        }
        if (m_previews.Count >= 64)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "No animation preview slots are available.");
        }
        Guid revision = IsOpen(start.assetID) ? GetRevision(start.assetID) : Guid.Empty;
        if (revision != start.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The animation changed before playback.");
        }
        AnimationAsset? asset = revision != Guid.Empty
                                ? Read(start.assetID)
                                : m_assets.TryLoad(start.assetID, out AnimationAsset? imported) ? imported : null;
        if (asset is null)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "Animation is unavailable.");
        }
        AnimationPreviewPlayback playback;
        if (start.motionID == Guid.Empty)
        {
            playback = new AnimationPreviewPlayback(asset);
        }
        else if (asset.FindBlendTree(start.motionID) is { } tree)
        {
            playback = AnimationPreviewPlayback.ForBlendTree(asset, tree, start.speed);
        }
        else if (asset.motions.FirstOrDefault(item => item.id == start.motionID) is { } motion)
        {
            playback = new AnimationPreviewPlayback(asset, motion);
        }
        else
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The animation motion is unavailable.");
        }
        playback.Play();
        Guid id = Guid.NewGuid();
        m_previews.Add(id, new Preview(id, client, start, playback));
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string> { ["previewID"] = id.ToString("D") });
    }

    internal Preview GetPreview(Guid id)
        => m_previews.TryGetValue(id, out Preview? preview) ? preview : throw new ArgumentException("Unknown animation preview.");

    internal AnimationPreviewPlayback? FindPlayback(Guid id) => m_previews.GetValueOrDefault(id)?.playback;

    internal EditorActionResult ControlPreview(
        Guid client,
        Guid id,
        Func<AnimationPreviewPlayback, bool>? apply
    ) {
        if (!m_previews.TryGetValue(id, out Preview? preview) || preview.owner != client)
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The preview is not owned by this client.");
        }
        if (apply is null)
        {
            StopPreview(preview);
        }
        else if (!apply(preview.playback))
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The preview rejected this change.");
        }
        return EditorActionResult.Success();
    }

    private void AdvancePreviews()
    {
        if (m_previews.Count == 0) return;
        foreach (Preview preview in m_previews.Values)
        {
            AnimationPreviewStart source = preview.source;
            if (source.revision != Guid.Empty && (!IsOpen(source.assetID) || GetRevision(source.assetID) != source.revision))
            {
                StopPreview(preview);
                continue;
            }
            preview.playback.Advance();
        }
    }

    private void StopPreview(Preview preview)
    {
        m_previews.Remove(preview.id);
        preview.playback.Dispose();
    }

    internal sealed record Preview(
        Guid id,
        Guid owner,
        AnimationPreviewStart source,
        AnimationPreviewPlayback playback
    );
}
