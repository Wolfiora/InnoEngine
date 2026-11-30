namespace Inno.Editor.Interactions;

/// <summary>
/// Describes how presentation clients display an editor action. Presentation never authorizes or refuses execution.
/// </summary>
public readonly record struct EditorActionPresentation
{
    /// <summary>
    /// Creates the contextual presentation of an editor action.
    /// </summary>
    /// <param name="isVisible">
    /// Whether menus and toolbars include the action in the current context.
    /// </param>
    /// <param name="isChecked">
    /// Whether the action is currently presented as checked or active.
    /// </param>
    /// <param name="displayName">
    /// An optional contextual label that replaces the static placement label.
    /// </param>
    public EditorActionPresentation(
        bool isVisible = true,
        bool isChecked = false,
        string? displayName = null
    ) {
        this.isVisible = isVisible;
        this.isChecked = isChecked;
        this.displayName = displayName;
    }

    /// <summary>
    /// Gets whether menus and toolbars include the action.
    /// </summary>
    public bool isVisible { get; }

    /// <summary>
    /// Gets whether the action is presented as checked or active.
    /// </summary>
    public bool isChecked { get; }

    /// <summary>
    /// Gets an optional contextual display name.
    /// </summary>
    public string? displayName { get; }

    /// <summary>
    /// Gets a visible, unchecked presentation using the static placement label.
    /// </summary>
    public static EditorActionPresentation visible => new(true);

    /// <summary>
    /// Gets a presentation omitted from menus and toolbars.
    /// </summary>
    public static EditorActionPresentation hidden => new(false);
}
