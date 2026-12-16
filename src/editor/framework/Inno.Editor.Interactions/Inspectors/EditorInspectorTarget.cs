using System;
using Inno.Assets;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes the single selection whose Inspector content is being built.
/// </summary>
/// <param name="reference">
/// The exact scene, object, component or system reference, when inspecting a scene selection.
/// </param>
/// <param name="moduleID">
/// The active module's stable ID, when inspecting module configuration.
/// </param>
/// <param name="assetPath">
/// The source path when inspecting an asset.
/// </param>
/// <param name="documentID">
/// The shared document identity when inspecting an editable asset draft, or empty when no draft is open.
/// </param>
/// <param name="assetID">
/// The source asset identity when inspecting an asset.
/// </param>
/// <param name="revision">
/// The captured draft revision when inspecting a data asset draft.
/// </param>
/// <remarks>
/// The presentation uses default layouts for multiple or missing targets.
/// A registered Inspector can display an installed native asset without an editable draft.
/// The target identifies its owner without holding a live object or draft.
/// </remarks>
public sealed record EditorInspectorTarget(
    EditorObjectReference? reference = null,
    string? moduleID = null,
    AssetPath? assetPath = null,
    Guid documentID = default,
    Guid assetID = default,
    Guid revision = default
) {
    /// <summary>
    /// Gets whether this Inspector is displaying an asset from a read-only installed source.
    /// Views can continue to offer navigation and previews but must not submit asset edits.
    /// </summary>
    public bool isReadOnly => assetPath is { } path && path.source != AssetSourceID.project;
}
