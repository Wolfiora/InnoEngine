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
/// <param name="synchronous">
/// Whether to provide immediate analysis.
/// </param>
/// <param name="semantic">
/// Whether to provide asynchronous position and revision queries.
/// </param>
public sealed record AuthoringLanguage(
    string id,
    string title,
    bool synchronous = true,
    bool semantic = false
);
