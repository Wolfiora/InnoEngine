using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

/// <summary>
/// Carries either an exact session-scoped address or a preceding batch action's returned object.
/// </summary>
public sealed class EditorAutomationTarget
{
    /// <summary>
    /// Gets or initializes the numeric identity domain; used only for explicit addresses.
    /// </summary>
    public int domain { get; init; }

    /// <summary>
    /// Gets or initializes the exact runtime identity; never persisted as game content.
    /// </summary>
    public int runtimeID { get; init; }

    /// <summary>
    /// Gets or initializes the persistent identity checked against the live address.
    /// </summary>
    public Guid persistentID { get; init; }

    /// <summary>
    /// Gets or initializes a preceding action result name; empty selects the explicit address.
    /// </summary>
    public string result { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes the zero-based object index in a named action result.
    /// </summary>
    public int index { get; init; }

    /// <summary>
    /// Copies a validated query or action reference into neutral transport fields.
    /// </summary>
    /// <param name="reference">
    /// The current session's reference; no live object is retained.
    /// </param>
    /// <returns>
    /// A caller-owned address for this session only.
    /// </returns>
    public static EditorAutomationTarget Capture(EditorObjectReference reference)
        => new()
    {
        domain = reference.runtimeIdentity.domainID.value,
        runtimeID = reference.runtimeIdentity.runtimeID,
        persistentID = reference.persistentID
    };
}
