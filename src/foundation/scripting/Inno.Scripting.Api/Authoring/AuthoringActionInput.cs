namespace Inno.Scripting.Api;

/// <summary>
/// Captures the host facts available during a direct action.
/// </summary>
/// <param name="selectionCount">
/// Number of selected references.
/// </param>
/// <param name="historyFaulted">
/// Whether History has faulted.
/// </param>
/// <param name="label">
/// Caller-supplied text, or null when no argument is declared.
/// </param>
public sealed record AuthoringActionInput(
    int selectionCount,
    bool historyFaulted,
    string? label
);
