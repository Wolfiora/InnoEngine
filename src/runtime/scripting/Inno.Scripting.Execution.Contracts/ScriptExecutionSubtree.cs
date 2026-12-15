using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

/// <summary>
/// Persistent data for exact replay of a bounded selection of subtrees.
/// </summary>
/// <param name="rootIDs">
/// The durable identities of captured roots, in placement order.
/// </param>
/// <param name="content">
/// The serialized graph, encoded in base64url without runtime identities.
/// </param>
/// <param name="proof">
/// The issuing worker's authentication of the contents and stable placement.
/// </param>
public sealed record ScriptExecutionSubtree(
    ImmutableArray<Guid> rootIDs,
    string content,
    string proof
) {
    /// <summary>
    /// Maximum base64url characters in one subtree replay.
    /// </summary>
    public const int CONTENT_LIMIT = 40 * 1024;

    [JsonIgnore]
    internal bool isValid => !rootIDs.IsDefaultOrEmpty && rootIDs.Length <= ScriptExecutionSceneEdit.TARGET_LIMIT
                             && !rootIDs.Contains(Guid.Empty) && new HashSet<Guid>(rootIDs).Count == rootIDs.Length
                             && content is { Length: > 0 and <= CONTENT_LIMIT } && Base64Url.IsValid(content)
                             && proof is { Length: 43 } && Base64Url.IsValid(proof);
}

/// <summary>
/// Inserted or removed subtrees and their authoritative placements.
/// </summary>
/// <param name="targets">
/// The exact root registrations created or removed by the edit.
/// </param>
/// <param name="placements">
/// The roots' placements on the side of the edit where they exist.
/// </param>
/// <param name="subtree">
/// The persistent data required to restore or compare the selection.
/// </param>
/// <param name="existsAfter">
/// Whether the edit left the roots present.
/// </param>
public sealed record ScriptExecutionSubtreeChange(
    ImmutableArray<ScriptExecutionSceneTarget> targets,
    ImmutableArray<ScriptExecutionScenePlacement> placements,
    ScriptExecutionSubtree subtree,
    bool existsAfter
);
