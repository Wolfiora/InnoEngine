using System;
using System.Threading;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;

namespace Inno.Editor.Rendering;

public sealed partial class PipelineDocuments
{
    /// <summary>
    /// Gets the current opaque revision of an already open Pipeline draft without changing it.
    /// </summary>
    /// <param name="assetID">
    /// Persistent source identity in this workspace.
    /// </param>
    /// <returns>
    /// An owner-thread revision token for a subsequent explicit assignment.
    /// </returns>
    public Guid GetRevision(Guid assetID) => drafts.GetDraft(assetID).revision;

    /// <summary>
    /// Copies a detached Pipeline into an explicit assignment for the shared editing action.
    /// </summary>
    /// <param name="assetID">
    /// Open source identity.
    /// </param>
    /// <param name="candidate">
    /// Borrowed edited value, including neutral extension settings and canonical read-only asset references.
    /// </param>
    /// <param name="revision">
    /// Revision observed before reading and editing this candidate.
    /// </param>
    /// <returns>
    /// Independently owned data for <see cref="PipelineActionIDs.C_EDIT_DRAFT"/>. Capture does not publish or save.
    /// </returns>
    public AssetDraftAssignment CaptureAssignment(
        Guid assetID,
        RenderPipelineAsset candidate,
        Guid revision
    ) => drafts.CaptureAssignment(assetID, candidate, revision);

    internal EditorActionResult ApplyEdit(
        AssetDraftEdit edit,
        Guid operationID,
        CancellationToken cancellationToken
    ) => drafts.ApplyEdit(edit, operationID == Guid.Empty ? null : "gesture:" + operationID.ToString("N"), cancellationToken);
}
