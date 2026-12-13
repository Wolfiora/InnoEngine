using System;
using System.Threading;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Rendering.Assets;

namespace Inno.Editor.Shaders;

public sealed partial class MaterialDocuments
{
    /// <summary>
    /// Gets the current opaque revision of an already open Material draft without opening or changing it.
    /// </summary>
    /// <param name="assetID">
    /// Persistent source identity in this workspace.
    /// </param>
    /// <returns>
    /// An owner-thread revision token for a subsequent explicit assignment.
    /// </returns>
    public Guid GetRevision(Guid assetID) => m_documents.GetDraft(assetID).revision;

    /// <summary>
    /// Copies a detached Material into an assignment for the shared editing action.
    /// </summary>
    /// <param name="assetID">
    /// Open source identity.
    /// </param>
    /// <param name="candidate">
    /// Borrowed edited value; referenced assets remain canonical read-only inputs.
    /// </param>
    /// <param name="revision">
    /// Revision observed before reading and editing this candidate.
    /// </param>
    /// <returns>
    /// Independently owned data for <see cref="MaterialActionIDs.EDIT_DRAFT"/>. Capture does not publish or save.
    /// </returns>
    public AssetDraftAssignment CaptureAssignment(
        Guid assetID,
        MaterialAsset candidate,
        Guid revision
    ) => m_documents.CaptureAssignment(assetID, candidate, revision);

    internal AssetDraftAssignment CaptureDraft(Guid assetID) => m_documents.CaptureDraft(assetID);

    internal EditorActionResult ApplyEdit(
        AssetDraftEdit edit,
        Guid operationID,
        CancellationToken cancellationToken
    ) => m_documents.ApplyEdit(edit, operationID == Guid.Empty ? null : "gesture:" + operationID.ToString("N"), cancellationToken);
}
