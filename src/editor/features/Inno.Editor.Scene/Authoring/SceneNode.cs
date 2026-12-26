using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Detached scene, object, component or system in presentation order.
/// </summary>
/// <param name="reference">
/// Exact current address.
/// </param>
/// <param name="scene">
/// Owning scene.
/// </param>
/// <param name="parent">
/// Parent when present.
/// </param>
/// <param name="kind">
/// Role in the scene.
/// </param>
/// <param name="typeID">
/// Stable declared type.
/// </param>
/// <param name="typeName">
/// Declared type name.
/// </param>
/// <param name="name">
/// Display name.
/// </param>
/// <param name="isEditable">
/// Whether this target admits edits.
/// </param>
/// <param name="isDirty">
/// Whether it contains unsaved changes.
/// </param>
/// <param name="isMissing">
/// Whether its implementation is missing.
/// </param>
/// <param name="isEnabled">
/// Activation when applicable.
/// </param>
/// <param name="tag">
/// Object tag.
/// </param>
/// <param name="layerIndex">
/// Layer index.
/// </param>
/// <param name="index">
/// Index in the owning collection.
/// </param>
/// <param name="hierarchyRevision">
/// Revision used for optimistic moves.
/// </param>
public sealed record SceneNode(
    SceneTarget reference,
    SceneTarget scene,
    SceneTarget? parent,
    SceneObjectKind kind,
    Guid typeID,
    string typeName,
    string name,
    bool isEditable,
    bool isDirty,
    bool isMissing,
    bool? isEnabled,
    string? tag,
    int? layerIndex,
    int? index,
    ulong hierarchyRevision
);

/// <summary>
/// Identifies one live object in the issuing Editor session. Requery after a world or script replacement.
/// </summary>
/// <param name="domain">
/// Identity domain.
/// </param>
/// <param name="runtimeID">
/// Exact live object number.
/// </param>
/// <param name="persistentID">
/// Stable identity checked together with the live address.
/// </param>
public readonly record struct SceneTarget(
    int domain,
    int runtimeID,
    Guid persistentID
) {
    internal static SceneTarget Capture(EditorObjectReference reference)
        => new(reference.runtimeIdentity.domainID.value, reference.runtimeIdentity.runtimeID, reference.persistentID);
}

/// <summary>
/// One project asset with an optional live action target.
/// </summary>
/// <param name="path">
/// Project path.
/// </param>
/// <param name="persistentID">
/// Stable asset identity.
/// </param>
/// <param name="typeID">
/// Asset type identity.
/// </param>
/// <param name="typeName">
/// Declared asset type.
/// </param>
/// <param name="openTarget">
/// Live target for opening a scene.
/// </param>
/// <param name="prefabTarget">
/// Live target for instantiating a prefab.
/// </param>
public sealed record SceneAssetEntry(
    string path,
    Guid persistentID,
    Guid typeID,
    string typeName,
    SceneTarget? openTarget,
    SceneTarget? prefabTarget
);

/// <summary>
/// Final outcome from the Editor action owner.
/// </summary>
/// <param name="status">
/// Authoritative status.
/// </param>
/// <param name="message">
/// Diagnostic when refused.
/// </param>
/// <param name="objects">
/// Created or affected identities.
/// </param>
public sealed record SceneEditReceipt(
    EditorActionStatus status,
    string message,
    SceneTarget[] objects
) {
    /// <summary>
    /// Gets whether the action succeeded.
    /// </summary>
    public bool succeeded => status == EditorActionStatus.Succeeded;
}
