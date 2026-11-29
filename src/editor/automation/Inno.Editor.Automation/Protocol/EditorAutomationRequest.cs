using System;
using System.Text.Json;
using Inno.Editor.Scene;

namespace Inno.Editor.Automation;

/// <summary>
/// Describes one bounded automation operation without executable code or live Editor objects.
/// </summary>
/// <remarks>
/// Protocol version one supports actions, describe, query, execute, begin, commit, cancel, operation and batch.
/// A session validates request identity before dispatch. Batch steps may refer only to earlier named action results.
/// Arrays and JSON belong to the caller until the protocol copies them; do not mutate a request during dispatch.
/// </remarks>
public sealed class EditorAutomationRequest
{
    /// <summary>
    /// Gets or initializes the required protocol version.
    /// </summary>
    public int protocolVersion { get; init; } = 1;

    /// <summary>
    /// Gets or initializes a unique request identity used to retrieve a committed response without repeating a mutation.
    /// </summary>
    public Guid requestID { get; init; }

    /// <summary>
    /// Gets or initializes the preceding request identity inspected by a result lookup.
    /// A missing retained response is reported as Indeterminate and is never re-executed by that lookup.
    /// </summary>
    public Guid resultRequestID { get; init; }

    /// <summary>
    /// Gets or initializes the exact live Editor session identity.
    /// </summary>
    public Guid sessionID { get; init; }

    /// <summary>
    /// Gets or initializes the explicit operation name.
    /// </summary>
    public string operation { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes the action identifier for describe or execute.
    /// </summary>
    public string action { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes the exact argument contract returned by the action descriptor.
    /// </summary>
    public string argumentContract { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes a structured argument value; absence means the action has no argument.
    /// </summary>
    public JsonElement? arguments { get; init; }

    /// <summary>
    /// Gets or initializes ordered explicit targets, or prior batch-result references.
    /// </summary>
    public EditorAutomationTarget[] targets { get; init; } = [];

    /// <summary>
    /// Gets or initializes the routing area independently of keyboard or mouse focus.
    /// </summary>
    public string area { get; init; } = "editor/global";

    /// <summary>
    /// Gets or initializes the expected action catalog generation, or empty to resolve the current generation.
    /// </summary>
    public Guid expectedGeneration { get; init; }

    /// <summary>
    /// Gets or initializes the query name: selection, history, documents, diagnostics, scenes, objects, components, systems, types or properties.
    /// </summary>
    public string query { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes the component or system role for type queries.
    /// </summary>
    public SceneObjectKind kind { get; init; } = SceneObjectKind.Component;

    /// <summary>
    /// Gets or initializes the non-negative query page offset.
    /// </summary>
    public int offset { get; init; }

    /// <summary>
    /// Gets or initializes the query page size, at most one thousand.
    /// </summary>
    public int count { get; init; } = 100;

    /// <summary>
    /// Gets or initializes the owned edit handle for update, commit, cancel or operation queries.
    /// </summary>
    public Guid operationID { get; init; }

    /// <summary>
    /// Gets or initializes the edit label, or a step result name inside a batch.
    /// </summary>
    public string name { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes up to one hundred transactional action steps. Nested batches are rejected.
    /// </summary>
    public EditorAutomationRequest[] steps { get; init; } = [];
}
