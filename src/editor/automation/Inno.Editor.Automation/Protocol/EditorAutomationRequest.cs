using System;
using System.Text.Json;

namespace Inno.Editor.Automation;

/// <summary>
/// Describes one bounded automation operation without executable code or live Editor objects.
/// </summary>
/// <remarks>
/// Protocol version two supports session-issued object addresses, actions, describe, query, execute, begin, commit,
/// cancel, operation and batch.
/// A session validates request identity before dispatch. Batch steps may refer only to earlier named action results.
/// Arrays and JSON belong to the caller until the protocol copies them; do not mutate a request during dispatch.
/// </remarks>
public sealed record EditorAutomationRequest
{
    /// <summary>
    /// Gets or sets the required protocol version.
    /// </summary>
    public int protocolVersion { get; set; } = EditorAutomationProtocol.PROTOCOL_VERSION;

    /// <summary>
    /// Gets or sets a unique request identity used to retrieve a committed response without repeating a mutation.
    /// </summary>
    public Guid requestID { get; set; }

    /// <summary>
    /// Gets or sets the preceding request identity inspected by a result lookup.
    /// A missing retained response is reported as Indeterminate and is never re-executed by that lookup.
    /// </summary>
    public Guid resultRequestID { get; set; }

    /// <summary>
    /// Gets or sets the exact live Editor session identity.
    /// </summary>
    public Guid sessionID { get; set; }

    /// <summary>
    /// Gets or sets the explicit operation name.
    /// </summary>
    public string operation { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the action identifier for describe or execute.
    /// </summary>
    public string action { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the exact argument contract returned by the action descriptor.
    /// </summary>
    public string argumentContract { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a structured argument value; absence means the action has no argument.
    /// </summary>
    public JsonElement? arguments { get; set; }

    /// <summary>
    /// Gets or sets ordered explicit targets, or prior batch-result references.
    /// </summary>
    public EditorAutomationTarget[] targets { get; set; } = [];

    /// <summary>
    /// Gets or sets the routing area independently of keyboard or mouse focus.
    /// </summary>
    public string area { get; set; } = "editor/global";

    /// <summary>
    /// Gets or sets the expected action or query catalog generation, or empty to resolve the current generation.
    /// </summary>
    public Guid expectedGeneration { get; set; }

    /// <summary>
    /// Gets or sets the query name: selection, history, panels, previews, documents, diagnostics, scenes, objects,
    /// components, systems, types or properties.
    /// </summary>
    public string query { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the non-negative query page offset.
    /// </summary>
    public int offset { get; set; }

    /// <summary>
    /// Gets or sets the query page size, at most one thousand.
    /// </summary>
    public int count { get; set; } = 100;

    /// <summary>
    /// Gets or sets the last journal cursor already observed by an <c>events</c> request.
    /// </summary>
    public long after { get; set; }

    /// <summary>
    /// Gets or sets the event families an <c>events</c> request returns; empty returns every family.
    /// </summary>
    public string[] kinds { get; set; } = [];

    /// <summary>
    /// Gets or sets the owned edit handle for update, commit, cancel or operation queries.
    /// </summary>
    public Guid operationID { get; set; }

    /// <summary>
    /// Gets or sets the edit label, or a step result name inside a batch.
    /// </summary>
    public string name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets up to one hundred transactional action steps. Nested batches are rejected.
    /// </summary>
    public EditorAutomationRequest[] steps { get; set; } = [];
}
