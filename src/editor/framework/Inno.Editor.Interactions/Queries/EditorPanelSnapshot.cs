namespace Inno.Editor.Interactions;

/// <summary>
/// Captures a panel's declaration and visibility without retaining its instance or plugin generation.
/// </summary>
/// <param name="id">
/// The stable ID accepted by panel actions.
/// </param>
/// <param name="title">
/// The declared user-facing title.
/// </param>
/// <param name="isOpen">
/// Whether the owner has requested the panel to be visible.
/// </param>
/// <param name="isClosing">
/// Whether resources from its previous visible interval are still retiring.
/// </param>
/// <param name="isAvailable">
/// Whether the active contribution is attached and has not been quarantined.
/// </param>
public sealed record EditorPanelSnapshot(
    string id,
    string title,
    bool isOpen,
    bool isClosing,
    bool isAvailable
);
