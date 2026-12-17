using System;
using Inno.Core.Mathematics;

namespace Inno.Editor.Rendering;

/// <summary>
/// Describes a selectable tool that routes a completed gesture to a detached element or asset editor.
/// </summary>
/// <param name="id">
/// Stable tool identifier within the contributor.
/// </param>
/// <param name="label">
/// Caption shown by the viewport.
/// </param>
/// <param name="elementID">
/// Persistent identity of a component on the selected object in the active scene.
/// </param>
/// <param name="control">
/// Control identifier sent to the editor for this hit.
/// </param>
/// <param name="origin">
/// Local position at the top left of the viewport.
/// </param>
/// <param name="horizontal">
/// Local displacement across the full viewport width.
/// </param>
/// <param name="vertical">
/// Local displacement across the full viewport height.
/// </param>
/// <param name="handle">
/// Normalized handle position, or null to accept a stroke anywhere in the view.
/// </param>
/// <param name="assetID">
/// Optional source referenced by the component. An empty identity edits the component itself.
/// </param>
public sealed record EditorViewportControl(
    string id,
    string label,
    Guid elementID,
    string control,
    Vector2 origin,
    Vector2 horizontal,
    Vector2 vertical,
    Vector2? handle = null,
    Guid assetID = default
);
