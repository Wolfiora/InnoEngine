using System;
using Inno.Assets;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes the single selection whose Inspector content is being built.
/// </summary>
/// <param name="reference">
/// The live scene, object, component or system identity, when inspecting a scene selection.
/// </param>
/// <param name="moduleID">
/// The active module's stable ID, when inspecting module configuration.
/// </param>
/// <param name="assetPath">
/// The source path when inspecting a data asset draft.
/// </param>
/// <param name="documentID">
/// The shared document identity when inspecting a data asset draft.
/// </param>
/// <param name="assetID">
/// The source asset identity when inspecting a data asset draft.
/// </param>
/// <param name="revision">
/// The captured draft revision when inspecting a data asset draft.
/// </param>
/// <remarks>
/// The presentation uses default layouts for multiple targets, missing targets and read-only selections.
/// The target identifies its owner without holding a live object or draft.
/// </remarks>
public sealed record EditorInspectorTarget(
    EditorObjectReference? reference = null,
    string? moduleID = null,
    AssetPath? assetPath = null,
    Guid documentID = default,
    Guid assetID = default,
    Guid revision = default
);
