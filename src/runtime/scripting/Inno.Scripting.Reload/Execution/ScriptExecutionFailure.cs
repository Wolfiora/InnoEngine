namespace Inno.Scripting.Reload;

/// <summary>
/// Identifies the boundary at which a world lost publication or exchange authority.
/// </summary>
public enum ScriptExecutionFailure
{
    /// <summary>
    /// The generation is preparing or has published.
    /// </summary>
    None,
    /// <summary>
    /// The session has no candidate or published generation.
    /// </summary>
    NoActiveGeneration,
    /// <summary>
    /// The owner is retiring the session or its process.
    /// </summary>
    Retired,
    /// <summary>
    /// Another generation owns the supervisor.
    /// </summary>
    AuthorityLost,
    /// <summary>
    /// The active process no longer accepts exchanges.
    /// </summary>
    AdmissionClosed,
    /// <summary>
    /// The operating system reported process exit.
    /// </summary>
    ProcessExited,
    /// <summary>
    /// Candidate preparation failed before handoff.
    /// </summary>
    PreparationFailed,
    /// <summary>
    /// The candidate failed at the publication boundary.
    /// </summary>
    PublicationFailed,
    /// <summary>
    /// The authenticated connection failed during a request.
    /// </summary>
    ExchangeFailed,
    /// <summary>
    /// Preparation or an exchange exceeded its deadline.
    /// </summary>
    DeadlineExceeded
}
