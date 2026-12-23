using System.Collections.Generic;
using Inno.Core.Input;
using Inno.Input;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Reports device and action readings from the most recent Play input frame.
/// </summary>
/// <param name="frameIndex">
/// The sampled frame index, or zero outside Play.
/// </param>
/// <param name="keysPressed">
/// The raw keys pressed during the frame.
/// </param>
/// <param name="buttonsPressed">
/// The raw pointer buttons pressed during the frame.
/// </param>
/// <param name="pointerX">
/// The raw horizontal pointer coordinate in window pixels.
/// </param>
/// <param name="pointerY">
/// The raw vertical pointer coordinate in window pixels.
/// </param>
/// <param name="devices">
/// The raw device readings for connected instances.
/// </param>
/// <param name="actions">
/// The input action readings keyed by profile action ID.
/// </param>
/// <param name="edges">
/// The activation edges in evaluation order.
/// </param>
/// <param name="diagnostics">
/// Binding diagnostics for the sampled frame.
/// </param>
public sealed record EditorInputMonitor(
    long frameIndex,
    IReadOnlyCollection<KeyCode> keysPressed,
    IReadOnlyCollection<MouseButton> buttonsPressed,
    float pointerX,
    float pointerY,
    IReadOnlyList<EditorInputDeviceReading> devices,
    IReadOnlyDictionary<string, EditorInputActionReading> actions,
    IReadOnlyList<InputActionEdge> edges,
    IReadOnlyList<string> diagnostics
);
