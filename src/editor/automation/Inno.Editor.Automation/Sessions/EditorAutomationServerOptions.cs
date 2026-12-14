using System;

namespace Inno.Editor.Automation;

/// <summary>
/// Selects bounded resources for a local Editor endpoint; no project or platform service is inferred.
/// </summary>
public sealed class EditorAutomationServerOptions
{
    /// <summary>
    /// Gets the absolute project directory already owned by the Editor host.
    /// </summary>
    public required string projectDirectory { get; init; }

    /// <summary>
    /// Gets the dedicated current-user discovery directory whose permissions this endpoint maintains.
    /// </summary>
    public required string discoveryDirectory { get; init; }

    /// <summary>
    /// Gets the simultaneous client limit, from one through sixty-four.
    /// </summary>
    public int maximumConnections { get; init; } = 16;

    /// <summary>
    /// Gets the bounded incoming request capacity, from one through one thousand.
    /// </summary>
    public int queueCapacity { get; init; } = 64;

    /// <summary>
    /// Gets the session-lifetime request identity limit. Admission stops at capacity so an evicted result can never execute again.
    /// </summary>
    public int maximumRememberedRequests { get; init; } = 100_000;

    /// <summary>
    /// Gets the completed response cache budget in bytes. Older outcomes become Indeterminate while their request identities remain reserved.
    /// </summary>
    public int responseCacheBytes { get; init; } = 16 * 1024 * 1024;

    /// <summary>
    /// Gets the host's monotonic clock for retained artifact bytes. Transport deadlines use real time.
    /// </summary>
    public TimeProvider artifactClock { get; init; } = TimeProvider.System;
}
