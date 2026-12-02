using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

/// <summary>
/// Carries either an exact session-scoped address or a preceding batch action's returned object.
/// </summary>
public sealed class EditorAutomationTarget
{
    /// <summary>
    /// Gets or sets the Editor session that issued this live address.
    /// </summary>
    public Guid sessionID { get; set; }

    /// <summary>
    /// Gets or sets the numeric identity domain; used only for explicit addresses.
    /// </summary>
    public int domain { get; set; }

    /// <summary>
    /// Gets or sets the exact runtime identity; never persisted as game content.
    /// </summary>
    public int runtimeID { get; set; }

    /// <summary>
    /// Gets or sets the persistent identity checked against the live address.
    /// </summary>
    public Guid persistentID { get; set; }

    /// <summary>
    /// Gets or sets a preceding action result name; empty selects the explicit address.
    /// </summary>
    public string result { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the zero-based object index in a named action result.
    /// </summary>
    public int index { get; set; }

    /// <summary>
    /// Copies a validated query or action reference into neutral transport fields.
    /// </summary>
    /// <param name="reference">
    /// The current session's reference; no live object is retained.
    /// </param>
    /// <param name="sessionID">
    /// The non-empty session identity that issued the reference.
    /// </param>
    /// <returns>
    /// A caller-owned address bound to the issuing session.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The session identity is empty.
    /// </exception>
    public static EditorAutomationTarget Capture(
        EditorObjectReference reference,
        Guid sessionID
    ) {
        if (sessionID == Guid.Empty)
        {
            throw new ArgumentException("A live Editor session identity is required.", nameof(sessionID));
        }
        return new EditorAutomationTarget
        {
            sessionID = sessionID,
            domain = reference.runtimeIdentity.domainID.value,
            runtimeID = reference.runtimeIdentity.runtimeID,
            persistentID = reference.persistentID
        };
    }
}
