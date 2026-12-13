using Inno.Extensibility.Reload;

namespace Inno.Scripting.Reload;

/// <summary>
/// Coordinates host-owned state with an atomic script assembly generation transition.
/// </summary>
public interface IScriptReloadCoordinator
{
    /// <summary>
    /// Prepares host registrations for a worker without changing the published registry.
    /// </summary>
    /// <param name="session">
    /// The project connection.
    /// </param>
    /// <param name="manifest">
    /// Candidate declarations.
    /// </param>
    /// <returns>
    /// A reversible registration update, or null when the host has no projection.
    /// </returns>
    IGenerationChange? PrepareAuthoring(
        ScriptAuthoringSession session,
        AuthoringManifest manifest
    );

    /// <summary>
    /// Records the published connection for workbenches that start after activation.
    /// </summary>
    /// <param name="session">
    /// The connection whose publication just completed.
    /// </param>
    void AuthoringPublished(ScriptAuthoringSession session);

    /// <summary>
    /// Requests diagnostics derived from the active host generation to be republished.
    /// </summary>
    void RefreshDiagnostics();
}
