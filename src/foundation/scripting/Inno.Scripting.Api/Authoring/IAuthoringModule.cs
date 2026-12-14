namespace Inno.Scripting.Api;

/// <summary>
/// Declares an Editor feature and its optional font glyph configuration.
/// </summary>
public interface IAuthoringModule
{
    /// <summary>
    /// Gets the stable per-project configuration key.
    /// </summary>
    string id { get; }

    /// <summary>
    /// Gets the optional binding supplied by this module.
    /// </summary>
    AuthoringIcon? icon { get; }
}
