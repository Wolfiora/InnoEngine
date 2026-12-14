namespace Inno.Scripting.Api;

/// <summary>
/// Provides a dockable panel without retaining a host control.
/// </summary>
public interface IAuthoringPanel
{
    /// <summary>
    /// Gets the content for this generation.
    /// </summary>
    AuthoringPanel panel { get; }
}
