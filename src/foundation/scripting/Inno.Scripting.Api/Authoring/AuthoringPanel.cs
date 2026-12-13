namespace Inno.Scripting.Api;

/// <summary>
/// Describes the host-rendered content of a dockable project panel.
/// </summary>
/// <param name="id">
/// Stable panel key.
/// </param>
/// <param name="title">
/// Tab title.
/// </param>
/// <param name="defaultOpen">
/// Visibility before a layout is saved.
/// </param>
/// <param name="labels">
/// Text rows to display in order.
/// </param>
public sealed record AuthoringPanel(
    string id,
    string title,
    bool defaultOpen,
    string[] labels
);
