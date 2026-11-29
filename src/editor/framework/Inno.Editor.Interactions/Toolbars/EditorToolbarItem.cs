namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one resolved toolbar command.
/// </summary>
public sealed class EditorToolbarItem
{
    internal EditorToolbarItem(
        string actionID,
        EditorToolbarIcon icon,
        string tooltip,
        int order,
        EditorActionAvailability availability,
        EditorActionPresentation presentation
    ) {
        this.actionID = actionID;
        this.icon = icon;
        this.tooltip = tooltip;
        this.order = order;
        this.availability = availability;
        this.presentation = presentation;
    }

    /// <summary>
    /// Gets the stable action dispatched when this item is pressed.
    /// </summary>
    public string actionID { get; }

    /// <summary>
    /// Gets the resolved presentation-independent symbol.
    /// </summary>
    public EditorToolbarIcon icon { get; }

    /// <summary>
    /// Gets the resolved contextual tooltip.
    /// </summary>
    public string tooltip { get; }

    /// <summary>
    /// Gets the stable ordering value.
    /// </summary>
    public int order { get; }

    /// <summary>
    /// Gets whether the action can execute and the refusal reason shared with automation clients.
    /// </summary>
    public EditorActionAvailability availability { get; }

    /// <summary>
    /// Gets the contextual visibility, check state, and label.
    /// </summary>
    public EditorActionPresentation presentation { get; }
}
