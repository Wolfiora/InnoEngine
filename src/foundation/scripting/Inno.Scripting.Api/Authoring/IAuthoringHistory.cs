namespace Inno.Scripting.Api;

/// <summary>
/// Interprets a neutral History protocol for worker-owned extension state.
/// </summary>
public interface IAuthoringHistory
{
    /// <summary>
    /// Gets the stable protocol identifier.
    /// </summary>
    string kind { get; }

    /// <summary>
    /// Checks or atomically applies a transition in the worker.
    /// </summary>
    /// <param name="transition">
    /// The host-owned entry and direction. Checks must preserve all state.
    /// </param>
    /// <returns>
    /// Empty on success, otherwise a rejection reason with state preserved.
    /// </returns>
    string Transition(AuthoringTransition transition);
}
