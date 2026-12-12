namespace Inno.Editor.Interactions;

/// <summary>
/// Describes a toolbar command targeting the shared Editor action router.
/// </summary>
/// <param name="label">
/// The user-facing caption.
/// </param>
/// <param name="request">
/// The action request with its explicit neutral targets and parameters.
/// </param>
public readonly record struct EditorSceneCommand(
    string label,
    EditorActionRequest request
);
