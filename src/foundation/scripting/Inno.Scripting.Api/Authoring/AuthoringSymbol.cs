namespace Inno.Scripting.Api;

/// <summary>
/// Provides a completion for the submitted text revision.
/// </summary>
/// <param name="name">
/// Suggested identifier.
/// </param>
/// <param name="description">
/// Hover text.
/// </param>
public sealed record AuthoringSymbol(
    string name,
    string description
);
