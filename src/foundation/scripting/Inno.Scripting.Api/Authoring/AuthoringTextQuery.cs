namespace Inno.Scripting.Api;

/// <summary>
/// Describes a read-only project query.
/// </summary>
/// <param name="id">
/// Stable query identity.
/// </param>
/// <param name="description">
/// Human-readable behavior.
/// </param>
public sealed record AuthoringTextQuery(
    string id,
    string description
);
