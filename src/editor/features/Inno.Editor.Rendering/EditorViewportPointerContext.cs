using System;
using Inno.Core.Identity;

namespace Inno.Editor.Rendering;

/// <summary>
/// Supplies normalized pointer interaction over one rendered viewport.
/// </summary>
public sealed class EditorViewportPointerContext
{
    internal EditorViewportPointerContext(
        EditorViewportContext viewport,
        float x,
        float y,
        int button
    ) {
        this.viewport = viewport;
        this.x = Math.Clamp(x, 0f, 1f);
        this.y = Math.Clamp(y, 0f, 1f);
        this.button = button;
    }

    /// <summary>
    /// Gets the owning frame-only viewport context.
    /// </summary>
    public EditorViewportContext viewport { get; }

    /// <summary>
    /// Gets normalized horizontal pointer position.
    /// </summary>
    public float x { get; }

    /// <summary>
    /// Gets normalized vertical pointer position.
    /// </summary>
    public float y { get; }

    /// <summary>
    /// Gets the platform-independent pointer button index.
    /// </summary>
    public int button { get; }

    /// <summary>
    /// Requests a selection change after this pointer callback completes successfully.
    /// </summary>
    /// <param name="target">
    /// The live object under the pointer, or <see langword="null"/> to clear the selection.
    /// </param>
    public void Select(IdentityObject? target)
    {
        this.target = target;
        selectionRequested = true;
    }

    internal bool selectionRequested { get; private set; }
    internal IdentityObject? target { get; private set; }
}
