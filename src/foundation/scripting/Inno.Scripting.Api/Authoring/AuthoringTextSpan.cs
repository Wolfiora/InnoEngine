namespace Inno.Scripting.Api;

/// <summary>
/// Assigns syntax styles to a range of the current draft.
/// </summary>
/// <param name="offset">
/// First character index.
/// </param>
/// <param name="length">
/// Number of characters.
/// </param>
/// <param name="styles">
/// Style keys in descending order of preference.
/// </param>
public sealed record AuthoringTextSpan(
    int offset,
    int length,
    string[] styles
);
