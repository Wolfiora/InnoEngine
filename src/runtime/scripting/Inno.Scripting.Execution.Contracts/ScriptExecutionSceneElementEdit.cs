using System;
using System.Buffers.Text;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

/// <summary>
/// Identifies the collection addressed by a scene element edit.
/// </summary>
public enum ScriptExecutionSceneElementKind
{
    /// <summary>
    /// The components owned by one game object.
    /// </summary>
    Component,
    /// <summary>
    /// The systems owned by one scene.
    /// </summary>
    System
}

/// <summary>
/// Detached state for replay in the worker generation that issued it.
/// </summary>
/// <param name="persistentID">
/// The identity to restore or compare.
/// </param>
/// <param name="content">
/// The serialized element state encoded as base64url.
/// </param>
/// <param name="proof">
/// The issuing worker's authentication of the state and its placement.
/// </param>
public sealed record ScriptExecutionSceneElementReplay(
    Guid persistentID,
    string content,
    string proof
) {
    /// <summary>
    /// The maximum base64url length of a detached element state.
    /// </summary>
    public const int CONTENT_LIMIT = 40 * 1024;

    [JsonIgnore]
    internal bool isValid => persistentID != Guid.Empty
                             && content is { Length: > 0 and <= CONTENT_LIMIT } && Base64Url.IsValid(content)
                             && proof is { Length: 43 } && Base64Url.IsValid(proof);
}

/// <summary>
/// A typed request to add, remove or restore a component or system.
/// </summary>
/// <param name="kind">
/// The kind of collection.
/// </param>
/// <param name="typeID">
/// The stable declared element type.
/// </param>
/// <param name="index">
/// The exact element position, or the observed append position on initial add.
/// </param>
/// <param name="replay">
/// The authoritative state for History replay, otherwise null.
/// </param>
public sealed record ScriptExecutionSceneElementEdit(
    ScriptExecutionSceneElementKind kind,
    Guid typeID,
    int index,
    ScriptExecutionSceneElementReplay? replay = null
) {
    [JsonIgnore]
    internal bool isValid => Enum.IsDefined(kind) && typeID != Guid.Empty && index >= 0
                             && (replay is null || replay.isValid);
}

/// <summary>
/// An applied element edit and the data required to reverse it.
/// </summary>
/// <param name="scene">
/// The exact scene containing the collection.
/// </param>
/// <param name="owner">
/// The exact collection owner registration.
/// </param>
/// <param name="target">
/// The exact created or removed element registration.
/// </param>
/// <param name="element">
/// The element's type, authoritative position and detached state.
/// </param>
/// <param name="existsAfter">
/// Whether the edit left the element present.
/// </param>
public sealed record ScriptExecutionSceneElementChange(
    ScriptExecutionSceneTarget scene,
    ScriptExecutionSceneTarget owner,
    ScriptExecutionSceneTarget target,
    ScriptExecutionSceneElementEdit element,
    bool existsAfter
);
