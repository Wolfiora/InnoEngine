using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

public sealed partial class DataAssetDocuments
{
    /// <summary>
    /// Reports whether this document owner can open the mounted path.
    /// </summary>
    /// <param name="path">
    /// Source selected in the asset browser.
    /// </param>
    /// <returns>
    /// True for native sources and active typed document extensions.
    /// </returns>
    public bool Supports(AssetPath path)
        => path.localPath.EndsWith(".iasset", StringComparison.OrdinalIgnoreCase) || OwnsEditorSource(path.localPath);

    /// <summary>
    /// Checks the active editor declaration for an asset.
    /// </summary>
    /// <param name="path">
    /// Mounted path.
    /// </param>
    /// <returns>
    /// True when an isolated editor can draw this source.
    /// </returns>
    public bool HasEditor(AssetPath path) => m_sources.HasEditor(path);

    /// <summary>
    /// Resolves the first mounted document matching a panel's declared type.
    /// </summary>
    /// <param name="typeID">
    /// Stable type of the required document.
    /// </param>
    /// <param name="candidates">
    /// Referenced asset identities in selection order.
    /// </param>
    /// <returns>
    /// A document source or an invalid path when no reference matches.
    /// </returns>
    public AssetPath ResolveEditorPath(
        Guid typeID,
        Guid[] candidates
    ) {
        foreach (Guid id in candidates)
        {
            if (m_assets.TryGetInfo(id, out AssetInfo? info) && info is not null
                && info.stableAssetTypeID == typeID && HasEditor(info.assetPath)
            ) {
                return info.assetPath;
            }
        }
        return default;
    }

    /// <summary>
    /// Reads the neutral document identity for an open source.
    /// </summary>
    /// <param name="id">
    /// Source identity.
    /// </param>
    /// <returns>
    /// Workspace document identity.
    /// </returns>
    public Guid GetDocumentID(Guid id) => m_drafts.RequireOpen(id).documentID;

    /// <summary>
    /// Reads the current revision of an open source.
    /// </summary>
    /// <param name="id">
    /// Source identity.
    /// </param>
    /// <returns>
    /// The latest optimistic concurrency token.
    /// </returns>
    public Guid GetRevision(Guid id) => m_drafts.RequireOpen(id).revision;

    /// <summary>
    /// Reads source image bytes for a mounted document preview.
    /// </summary>
    /// <param name="id">
    /// Referenced image identity.
    /// </param>
    /// <param name="outputName">
    /// Published image output or an empty string for the source image.
    /// </param>
    /// <returns>
    /// The encoded image, or null when the reference is unavailable.
    /// </returns>
    public byte[]? ReadImage(
        Guid id,
        string outputName
    ) {
        if (outputName.Length > 0)
        {
            if (!m_assets.TryGetArtifact(id, outputName, out _))
            {
                return null;
            }
            using ArtifactLease artifact = m_assets.AcquireArtifact(id, outputName);
            return artifact.ReadAllBytes();
        }
        if (!m_assets.TryGetInfo(id, out AssetInfo? info) || info is null)
        {
            return null;
        }
        string path = info.assetPath.localPath;
        return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
               || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
               ? m_sources.Read(info.assetPath).bytes
               : null;
    }

    /// <summary>
    /// Captures a document for its editor and commits a response only to the same open revision.
    /// </summary>
    /// <param name="id">
    /// Persistent source identity.
    /// </param>
    /// <param name="input">
    /// One presentation interaction.
    /// </param>
    /// <param name="cancellationToken">
    /// Signals that the current view has retired.
    /// </param>
    /// <returns>
    /// The host presentation for this draft.
    /// </returns>
    public async Task<AssetEditorPage> PresentAsync(
        Guid id,
        AssetEditorInput input,
        CancellationToken cancellationToken
    ) {
        AssetDraftAssignment current = m_drafts.CaptureDraft(id);
        AssetDraftDocuments<AssetObject>.Draft draft = m_drafts.RequireOpen(id);
        AssetEditorPage response = await m_sources.EditAsync(
            id,
            current.revision,
            current.data,
            draft.readOnly,
            input,
            cancellationToken
        );
        ApplyPage(draft, current, input, response, cancellationToken);
        return response;
    }

    /// <summary>
    /// Opens an editable source by its current project identity and returns its draft revision.
    /// </summary>
    /// <param name="assetID">
    /// Referenced source identity supplied by the selection.
    /// </param>
    /// <returns>
    /// The open draft revision used to reject stale input.
    /// </returns>
    public Guid OpenEditorSource(Guid assetID)
    {
        if (!m_assets.TryGetInfo(assetID, out AssetInfo? info) || info is null || !HasEditor(info.assetPath))
        {
            throw new InvalidOperationException($"Asset '{assetID}' has no active source editor.");
        }
        return GetRevision(Open(info.assetPath));
    }

    private void ApplyPage(
        AssetDraftDocuments<AssetObject>.Draft draft,
        AssetDraftAssignment current,
        AssetEditorInput input,
        AssetEditorPage response,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        if (m_drafts.RequireOpen(draft.id) != draft || draft.revision != current.revision)
        {
            throw new InvalidOperationException("The document changed while the editor was preparing its response.");
        }
        if (response.replacement is { } candidate && !candidate.AsSpan().SequenceEqual(current.data))
        {
            if (draft.readOnly || input.control.Length == 0 && input.command is null)
            {
                throw new InvalidOperationException("Only an explicit interaction can edit a writable source.");
            }
            AssetObject before = m_sources.Decode<AssetObject>(current.data);
            AssetObject after = m_sources.Decode<AssetObject>(candidate);
            m_sources.ValidateEditorAssignment(before, after);
            current.data = candidate;
            EditorActionResult result = m_drafts.ApplyEdit(new AssetDraftEdit { entries = [current] }, response.gesture, cancellationToken);
            if (!result.succeeded)
            {
                throw new InvalidOperationException(result.message);
            }
        }
    }

    private bool OwnsEditorSource(string path)
        => m_assets.templates.Any(template => (
            path.EndsWith(template.extension, StringComparison.OrdinalIgnoreCase)
            && m_assets.dataTypes.Any(type => type.hasEditor && type.id == template.typeID)
        ));
}
