namespace Inno.Scripting.Api;

/// <summary>
/// Declares a host-owned persisted asset reference.
/// </summary>
public interface IAuthoringSetting
{
    /// <summary>
    /// Gets the setting identity and field descriptor.
    /// </summary>
    AuthoringSetting setting { get; }
}

/// <summary>
/// Declares one asset reference in the Editor settings document.
/// </summary>
/// <param name="path">
/// Stable slash-delimited settings path.
/// </param>
/// <param name="property">
/// Persisted reference token key.
/// </param>
/// <param name="field">
/// The field presented by the host.
/// </param>
public sealed record AuthoringSetting(
    string path,
    string property,
    AuthoringReference field
);
