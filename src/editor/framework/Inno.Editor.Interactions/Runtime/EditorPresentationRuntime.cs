using Inno.Core.Events;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns the Editor interaction runtime and its presentation-specific lifetime.
/// </summary>
public abstract class EditorPresentationRuntime : EditorRuntime
{
    /// <summary>
    /// Creates a presentation runtime over the context owned by the Editor session.
    /// </summary>
    /// <param name="context">
    /// The borrowed context for the active session.
    /// </param>
    protected EditorPresentationRuntime(EditorContext context)
        : base(context) {}

    /// <summary>
    /// Applies pending presentation updates before drawing the current frame.
    /// </summary>
    public abstract void PrepareFrame();

    /// <summary>
    /// Presents the current Editor frame on the owner thread.
    /// </summary>
    public abstract void Draw();

    /// <summary>
    /// Routes an Editor key press from the host.
    /// </summary>
    /// <param name="keyEvent">
    /// The window input event for the current session.
    /// </param>
    public abstract void HandleKeyPressed(KeyPressedEvent keyEvent);

    /// <summary>
    /// Retires active gestures and freezes extension state before the host saves its final layout.
    /// </summary>
    public abstract void PrepareShutdown();
}
