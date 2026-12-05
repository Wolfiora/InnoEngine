using System;

namespace Inno.Editor.Automation;

/// <summary>
/// Describes one local Editor endpoint without granting authority over another session or project.
/// </summary>
/// <remarks>
/// Discovery records may outlive a crashed process. A client must complete the same-user pipe handshake
/// and compare the session identity before treating this record as a live Editor.
/// </remarks>
public sealed class EditorAutomationSession
{
    /// <summary>
    /// Gets or initializes the protocol required by this endpoint.
    /// </summary>
    public int protocolVersion { get; init; } = EditorAutomationProtocol.C_PROTOCOL_VERSION;

    /// <summary>
    /// Gets or initializes this host lifetime's unique identity.
    /// </summary>
    public Guid sessionID { get; init; }

    /// <summary>
    /// Gets or initializes the absolute project root owned by the host.
    /// </summary>
    public string projectDirectory { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes the owning process number for display; it does not establish liveness or authority.
    /// </summary>
    public int processID { get; init; }

    /// <summary>
    /// Gets or initializes the UTC endpoint creation time.
    /// </summary>
    public DateTimeOffset startedAt { get; init; }

    /// <summary>
    /// Gets or initializes the session-qualified same-user pipe name.
    /// </summary>
    public string pipeName { get; init; } = string.Empty;
}
