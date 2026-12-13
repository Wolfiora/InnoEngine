namespace Inno.Scripting.Reload;

/// <summary>
/// Coordinates host-owned state with an atomic script assembly generation transition.
/// </summary>
public interface IScriptReloadCoordinator
{
    /// <summary>
    /// Requests diagnostics derived from the active host generation to be republished.
    /// </summary>
    void RefreshDiagnostics();
}
