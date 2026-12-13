using System.Collections.Generic;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

/// <summary>
/// Captures a Shader graph and its port diagnostics together for isolated inspection and editing.
/// </summary>
/// <param name="assignment">
/// Caller-owned graph bytes and the identities required to submit an edit.
/// </param>
/// <param name="revision">
/// Monotonic presentation revision within this document.
/// </param>
/// <param name="isDirty">
/// Whether the graph differs from its persisted source.
/// </param>
/// <param name="isAvailable">
/// Whether the owner can use this graph.
/// </param>
/// <param name="readOnly">
/// Whether the source is protected from writes.
/// </param>
/// <param name="error">
/// Current persistence or import diagnostic.
/// </param>
/// <param name="ports">
/// Typed ports keyed by serialized node identity.
/// </param>
/// <param name="missingPorts">
/// Endpoints retained for unavailable declarations.
/// </param>
/// <param name="nodeErrors">
/// Diagnostics keyed by serialized node identity.
/// </param>
public sealed record ShaderDraftSnapshot(
    AssetDraftAssignment assignment,
    ulong revision,
    bool isDirty,
    bool isAvailable,
    bool readOnly,
    string error,
    IReadOnlyDictionary<string, ShaderNodePort[]> ports,
    IReadOnlyList<GraphEndpoint> missingPorts,
    IReadOnlyDictionary<string, string> nodeErrors
) {
    private readonly GraphDocumentCodec m_graphCodec = new();

    /// <summary>
    /// Decodes a caller-owned graph for local editing without opening a document.
    /// </summary>
    /// <param name="serialization">
    /// Current local serialization registry.
    /// </param>
    /// <returns>
    /// An independent graph candidate.
    /// </returns>
    public GraphDocument Read(SerializationRegistry serialization) => m_graphCodec.Decode(assignment.data, serialization);

    /// <summary>
    /// Encodes a candidate for the shared Shader edit action, retaining this snapshot's original revision.
    /// </summary>
    /// <param name="candidate">
    /// Detached graph after local changes.
    /// </param>
    /// <param name="name">
    /// History label for the edit.
    /// </param>
    /// <param name="serialization">
    /// Current local serialization registry.
    /// </param>
    /// <returns>
    /// A copied edit for <see cref="ShaderActionIDs.EDIT_DRAFT"/>. Execution rejects stale revisions.
    /// </returns>
    public ShaderGraphEdit CreateEdit(
        GraphDocument candidate,
        string name,
        SerializationRegistry serialization
    ) => new()
    {
        assignment = assignment with { data = m_graphCodec.Encode(candidate, serialization) },
        name = name
    };
}
