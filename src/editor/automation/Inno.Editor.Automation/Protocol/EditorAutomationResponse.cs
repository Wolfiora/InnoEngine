using System;
using System.Text.Json;

namespace Inno.Editor.Automation;

/// <summary>
/// Owns a neutral protocol outcome independently of live Editor services or plugin generations.
/// </summary>
public sealed record EditorAutomationResponse
{
    /// <summary>
    /// Gets or initializes the response protocol version.
    /// </summary>
    public int protocolVersion { get; init; } = EditorAutomationProtocol.C_PROTOCOL_VERSION;

    /// <summary>
    /// Gets or initializes the request identity this response completes.
    /// </summary>
    public Guid requestID { get; init; }

    /// <summary>
    /// Gets or initializes the exact session that handled this request.
    /// </summary>
    public Guid sessionID { get; init; }

    /// <summary>
    /// Gets or initializes an action status name, or a protocol rejection such as InvalidRequest or Indeterminate.
    /// </summary>
    public string status { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes a neutral explanation without retaining exceptions.
    /// </summary>
    public string message { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes owned query, descriptor or action-result data.
    /// </summary>
    public JsonElement? data { get; init; }

    /// <summary>
    /// Gets or initializes an artifact delivered to the original requester; retained receipts omit its bytes.
    /// </summary>
    public EditorAutomationArtifact? artifact { get; init; }
}
