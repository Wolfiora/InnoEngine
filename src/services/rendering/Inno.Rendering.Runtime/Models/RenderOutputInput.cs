using System;
using System.Collections.Generic;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Extensibility.Types;
using Inno.Input;

namespace Inno.Rendering.Runtime;

/// <summary>
/// Couples an immutable session input frame with output-local pointer coordinates and focus admission.
/// Ordered pointer changes retain the source snapshot's coordinates; pointerPosition is already mapped to output pixels.
/// </summary>
[StableTypeID("0fe2e29e-4826-5e41-9ebd-a3110e673b5e")]
public sealed class RenderOutputInput
{
    /// <summary>
    /// Creates an empty input projection with optional interaction suspension.
    /// </summary>
    /// <param name="interactionEnabled">
    /// Whether this output accepts interaction.
    /// </param>
    public RenderOutputInput(bool interactionEnabled = true)
    {
        this.snapshot = new InputSnapshot(0);
        this.interactionEnabled = interactionEnabled;
    }

    /// <summary>
    /// Creates a viewport input snapshot without retaining writable collections.
    /// </summary>
    /// <param name="pointerPosition">
    /// Pointer position in physical output pixels.
    /// </param>
    /// <param name="pointerInside">
    /// Whether the pointer is inside the interactive output.
    /// </param>
    /// <param name="snapshot">
    /// The owning session's immutable input frame.
    /// </param>
    /// <param name="interactionEnabled">
    /// Whether this output owns interaction. Disabled outputs expose empty input.
    /// </param>
    public RenderOutputInput(
        Vector2 pointerPosition,
        bool pointerInside,
        InputSnapshot snapshot,
        bool interactionEnabled = true
    ) {
        ArgumentNullException.ThrowIfNull(snapshot);
        this.pointerPosition = pointerPosition;
        this.pointerInside = pointerInside && interactionEnabled;
        this.snapshot = interactionEnabled ? snapshot : new InputSnapshot(0);
        this.interactionEnabled = interactionEnabled;
    }

    /// <summary>
    /// Gets the immutable keyboard, composition, pointer and device frame admitted for this output.
    /// </summary>
    public InputSnapshot snapshot { get; }

    /// <summary>
    /// Gets the output-local physical pointer position.
    /// </summary>
    public Vector2 pointerPosition { get; }

    /// <summary>
    /// Gets whether the pointer is within the interactive output.
    /// </summary>
    public bool pointerInside { get; }

    /// <summary>
    /// Gets wheel movement.
    /// </summary>
    public Vector2 scrollDelta => snapshot.scrollDelta;

    /// <summary>
    /// Gets physical keyboard modifiers.
    /// </summary>
    public KeyModifier modifiers => snapshot.modifiers;

    /// <summary>
    /// Gets keys newly pressed this frame.
    /// </summary>
    public IReadOnlyCollection<KeyCode> keysPressed => snapshot.keysPressed;

    /// <summary>
    /// Gets keys released this frame.
    /// </summary>
    public IReadOnlyCollection<KeyCode> keysReleased => snapshot.keysReleased;

    /// <summary>
    /// Gets pointer buttons newly pressed this frame.
    /// </summary>
    public IReadOnlyCollection<MouseButton> buttonsPressed => snapshot.mouseButtonsPressed;

    /// <summary>
    /// Gets pointer buttons released this frame.
    /// </summary>
    public IReadOnlyCollection<MouseButton> buttonsReleased => snapshot.mouseButtonsReleased;

    /// <summary>
    /// Gets ordered Unicode text commits.
    /// </summary>
    public IReadOnlyList<string> textInput => snapshot.textInput;

    /// <summary>
    /// Gets whether this output may dispatch gameplay interaction.
    /// </summary>
    public bool interactionEnabled { get; }
}
