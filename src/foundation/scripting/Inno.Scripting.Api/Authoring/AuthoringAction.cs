namespace Inno.Scripting.Api;

/// <summary>
/// Describes an extension command with optional menu placement.
/// </summary>
/// <param name="id">
/// Stable action identity.
/// </param>
/// <param name="title">
/// Display label.
/// </param>
/// <param name="description">
/// Human-readable behavior.
/// </param>
/// <param name="area">
/// Optional host routing area.
/// </param>
/// <param name="menu">
/// Optional path in that area's menu.
/// </param>
/// <param name="transactional">
/// Whether a client edit may invoke the command.
/// </param>
/// <param name="acceptsLabel">
/// Whether to require a structured label argument.
/// </param>
public sealed record AuthoringAction(
    string id,
    string title,
    string description = "",
    string area = "",
    string? menu = null,
    bool transactional = false,
    bool acceptsLabel = false
);
