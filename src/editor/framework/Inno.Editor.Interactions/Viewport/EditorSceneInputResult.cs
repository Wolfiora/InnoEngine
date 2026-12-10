namespace Inno.Editor.Interactions;

/// <summary>
/// Describes how a Scene input event was handled.
/// </summary>
/// <param name="handled">
/// Whether to stop routing this input.
/// </param>
/// <param name="capture">
/// Whether to retain capture for the pointer in this event.
/// </param>
/// <param name="release">
/// Whether to relinquish capture and commit the current gesture.
/// </param>
/// <param name="focus">
/// Whether to request keyboard focus for the viewport.
/// </param>
public readonly record struct EditorSceneInputResult(
    bool handled,
    bool capture = false,
    bool release = false,
    bool focus = false
);
