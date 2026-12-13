namespace Inno.Scripting.Api;

/// <summary>
/// Describes a detached History operation.
/// </summary>
/// <param name="payload">
/// Neutral bytes captured by the host.
/// </param>
/// <param name="redo">
/// True when replaying an edit.
/// </param>
/// <param name="apply">
/// True for commit and false for availability checks.
/// </param>
public sealed record AuthoringTransition(
    byte[] payload,
    bool redo,
    bool apply
);
