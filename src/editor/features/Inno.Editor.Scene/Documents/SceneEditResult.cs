using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// An independently owned scene edit outcome. Completion does not imply that a new projection was received.
/// </summary>
/// <param name="status">
/// The observed operation outcome.
/// </param>
/// <param name="message">
/// The reason for a non-success outcome.
/// </param>
/// <param name="requestID">
/// The worker request ID, or null when no worker request was sent.
/// </param>
public sealed record SceneEditResult(
    SceneEditStatus status,
    string? message = null,
    Guid? requestID = null
) {
    /// <summary>
    /// Gets the exact references created by the edit, in submission order, or an empty list.
    /// </summary>
    public IReadOnlyList<EditorObjectReference> createdObjects { get; internal init; } = [];

    /// <summary>
    /// Gets the number of changed objects when the operation reports a count.
    /// </summary>
    public int? changedObjectCount { get; internal init; }

    /// <summary>
    /// Gets whether the addressed world confirmed success.
    /// </summary>
    public bool succeeded => status is SceneEditStatus.Applied or SceneEditStatus.NoChange;

    internal string? savedAssetPath { get; init; }
}
