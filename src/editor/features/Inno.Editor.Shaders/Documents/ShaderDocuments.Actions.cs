using System;
using System.Linq;
using System.Threading;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    /// <summary>
    /// Copies the graph and its revision on the workspace owner thread, without changing History or writing recovery.
    /// </summary>
    /// <param name="source">
    /// Active source handle owned by this feature.
    /// </param>
    /// <returns>
    /// An independently editable graph snapshot; stale source handles throw before copying.
    /// </returns>
    public ShaderGraphSnapshot Read(ShaderDocument source)
    {
        GraphDocumentController controller = Controller(source);
        Guid token = Revision(source, controller);
        return new(
            controller.document.Clone(),
            controller.revision,
            token,
            IsDirty(source, controller),
            controller.isAvailable
        );
    }

    /// <summary>
    /// Encodes a detached graph for the shared editing action; capture neither applies the graph nor saves its source.
    /// </summary>
    /// <param name="source">
    /// Active source handle owned by this feature.
    /// </param>
    /// <param name="candidate">
    /// Caller-owned graph to copy through the standard graph codec.
    /// </param>
    /// <param name="token">
    /// Revision captured before preparing the candidate; execution rejects intervening writes, Undo and reopening.
    /// </param>
    /// <returns>
    /// Independently owned assignment bytes and stable identities.
    /// </returns>
    public AssetDraftAssignment CaptureAssignment(
        ShaderDocument source,
        GraphDocument candidate,
        Guid token
    ) {
        _ = Controller(source);
        ArgumentNullException.ThrowIfNull(candidate);
        return new AssetDraftAssignment
        {
            assetID = source.id,
            documentID = source.documentID,
            revision = token,
            data = m_graphCodec.Encode(candidate, m_serialization)
        };
    }

    internal ShaderGraphSnapshot ReadGraph(Guid assetID)
        => m_drafts.TryGetValue(assetID, out ShaderDocument? source)
           ? Read(source)
           : throw new ArgumentException("Open the shader document before checking it.");

    internal bool IsCurrent(
        Guid assetID,
        Guid token
    ) => m_drafts.TryGetValue(assetID, out ShaderDocument? source) && Revision(source, Controller(source)) == token;

    internal ShaderDraftSnapshot CaptureDraft(Guid assetID)
    {
        if (!m_drafts.TryGetValue(assetID, out ShaderDocument? source))
        {
            throw new InvalidOperationException("Open the Shader document before querying its draft.");
        }
        GraphDocumentController controller = Controller(source);
        RefreshPorts(source);
        return new ShaderDraftSnapshot(
            CaptureAssignment(source, controller.document, Revision(source, controller)),
            controller.revision,
            IsDirty(source, controller),
            controller.isAvailable,
            source.readOnly,
            source.error,
            source.ports.ToDictionary(static pair => pair.Key.value, static pair => pair.Value.ToArray()),
            source.missingPorts.ToArray(),
            source.nodeErrors.ToDictionary(static pair => pair.Key.value, static pair => pair.Value)
        );
    }

    internal EditorActionResult ApplyEdit(
        ShaderGraphEdit edit,
        Guid operationID,
        CancellationToken cancellationToken
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        AssetDraftAssignment assignment = edit.assignment;
        if (string.IsNullOrWhiteSpace(edit.name) || edit.name.Length > 256 || assignment.data is null || assignment.data.Length == 0)
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "A Shader edit requires graph data and a concise name.");
        }
        if (!m_drafts.TryGetValue(assignment.assetID, out ShaderDocument? source) || source.documentID != assignment.documentID)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.TargetUnavailable,
                "The Shader source is no longer open in this workspace."
            );
        }
        GraphDocumentController controller = Controller(source);
        if (source.readOnly || !controller.isAvailable)
        {
            return EditorActionResult.Failure(EditorActionStatus.Unavailable, "The Shader source is unavailable or read-only.");
        }
        if (Revision(source, controller) != assignment.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The Shader graph changed after this candidate was captured.");
        }
        GraphDocument candidate = m_graphCodec.Decode(assignment.data, m_serialization);
        cancellationToken.ThrowIfCancellationRequested();
        controller.ReplaceDocument(candidate, edit.name, operationID == Guid.Empty ? null : operationID.ToString("N"));
        Observe(source);
        return EditorActionResult.Success();
    }

    private static Guid Revision(
        ShaderDocument source,
        GraphDocumentController controller
    ) {
        if (source.tokenRevision != controller.revision)
        {
            source.tokenRevision = controller.revision;
            source.token = Guid.NewGuid();
        }
        return source.token;
    }
}
