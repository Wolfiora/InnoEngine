namespace Inno.Scripting.Api;

/// <summary>
/// Identifies a text analysis provider.
/// </summary>
/// <param name="id">
/// Language key used in document snapshots.
/// </param>
/// <param name="title">
/// Display name.
/// </param>
public sealed record AuthoringLanguage(
    string id,
    string title
);
