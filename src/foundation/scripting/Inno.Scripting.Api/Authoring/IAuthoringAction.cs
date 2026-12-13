namespace Inno.Scripting.Api;

/// <summary>
/// Provides a targetless action in an isolated project extension.
/// </summary>
public interface IAuthoringAction
{
    /// <summary>
    /// Gets the stable action and presentation metadata.
    /// </summary>
    AuthoringAction action { get; }

    /// <summary>
    /// Executes against a detached view of the host.
    /// </summary>
    /// <param name="invocation">
    /// Current selection and History facts and optional label argument.
    /// </param>
    /// <returns>
    /// An empty string on success, or the reason the action is unavailable.
    /// </returns>
    string Execute(AuthoringActionInput invocation);
}
