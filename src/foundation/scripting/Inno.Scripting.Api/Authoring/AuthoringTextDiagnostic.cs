namespace Inno.Scripting.Api;

/// <summary>
/// Describes a problem in a draft.
/// </summary>
/// <param name="offset">
/// First character index.
/// </param>
/// <param name="length">
/// Number of characters.
/// </param>
/// <param name="message">
/// Display message.
/// </param>
/// <param name="isError">
/// Whether the issue is an error.
/// </param>
public sealed record AuthoringTextDiagnostic(
    int offset,
    int length,
    string message,
    bool isError
);
