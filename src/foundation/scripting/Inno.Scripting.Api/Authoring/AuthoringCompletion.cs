namespace Inno.Scripting.Api;

/// <summary>
/// Describes a revision-bound text replacement.
/// </summary>
/// <param name="offset">
/// First replaced character.
/// </param>
/// <param name="length">
/// Number of characters to replace.
/// </param>
/// <param name="label">
/// Completion label.
/// </param>
/// <param name="description">
/// Completion documentation.
/// </param>
/// <param name="replacement">
/// Text to insert.
/// </param>
public sealed record AuthoringCompletion(
    int offset,
    int length,
    string label,
    string description,
    string replacement
);
