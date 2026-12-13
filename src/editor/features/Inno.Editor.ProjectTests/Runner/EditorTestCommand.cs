using System;

namespace Inno.Editor.ProjectTests;

/// <summary>
/// Identifies a catalog operation and its optional structured argument and exact scene target.
/// </summary>
/// <param name="id">
/// Action or query identifier.
/// </param>
/// <param name="argumentJson">
/// Optional argument in Editor value JSON.
/// </param>
/// <param name="target">
/// Persistent identity of a scene or object from the initial Edit snapshot, or empty for no target.
/// </param>
/// <param name="area">
/// Action routing area.
/// </param>
/// <param name="offset">
/// First query row.
/// </param>
/// <param name="count">
/// Maximum query rows.
/// </param>
public sealed record EditorTestCommand(
    string id,
    string? argumentJson = null,
    Guid target = default,
    string area = "editor/global",
    int offset = 0,
    int count = 100
);
