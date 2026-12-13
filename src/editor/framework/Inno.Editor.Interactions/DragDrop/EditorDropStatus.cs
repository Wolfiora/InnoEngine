namespace Inno.Editor.Interactions;

/// <summary>
/// Describes whether and how a target accepts the active drag.
/// </summary>
public readonly record struct EditorDropStatus
{
    /// <summary>
    /// Creates the compatibility and presentation state of a potential drop target.
    /// </summary>
    /// <param name="canDrop">
    /// Whether the active source may be delivered to the target.
    /// </param>
    /// <param name="visual">
    /// The standard visual requested for the target.
    /// </param>
    public EditorDropStatus(
        bool canDrop,
        EditorDropVisual visual
    ) {
        this.canDrop = canDrop;
        this.visual = visual;
    }

    /// <summary>
    /// Gets whether the active source may be dropped.
    /// </summary>
    public bool canDrop { get; }

    /// <summary>
    /// Gets the standard target visual.
    /// </summary>
    public EditorDropVisual visual { get; }
}
