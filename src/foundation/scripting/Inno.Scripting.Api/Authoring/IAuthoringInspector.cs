namespace Inno.Scripting.Api;

/// <summary>
/// Contributes a host-rendered property inspector for a project type.
/// </summary>
public interface IAuthoringInspector
{
    /// <summary>
    /// Gets the property declaration to validate before publication.
    /// </summary>
    AuthoringInspector inspector { get; }
}
