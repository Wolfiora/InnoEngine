using System;
using System.Collections.Immutable;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

/// <summary>
/// Detached Inspector data for one exact target in a published worker.
/// </summary>
/// <param name="identity">
/// The generation that produced the values.
/// </param>
/// <param name="target">
/// The inspected target's runtime and persistent identities.
/// </param>
/// <param name="properties">
/// Property rows in declaration order.
/// </param>
public sealed record ScriptExecutionInspection(
    ScriptExecutionIdentity identity,
    ScriptExecutionSceneTarget target,
    ImmutableArray<ScriptExecutionProperty> properties
) {
    internal const int BYTE_LIMIT = 256 * 1024;

    /// <summary>
    /// Maximum number of property rows published per target.
    /// </summary>
    public const int PROPERTY_LIMIT = 1000;

    /// <summary>
    /// Gets the content fingerprint of a received worker response.
    /// </summary>
    [JsonIgnore]
    public string fingerprint { get; private init; } = string.Empty;

    internal byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(this, SceneEditJsonContext.Default.ScriptExecutionInspection);

    internal static ScriptExecutionInspection Decode(
        ReadOnlySpan<byte> bytes,
        ScriptExecutionIdentity identity,
        ScriptExecutionSceneTarget target
    ) {
        ScriptExecutionInspection? inspection = JsonSerializer.Deserialize(bytes, SceneEditJsonContext.Default.ScriptExecutionInspection);
        if (inspection is null || inspection.identity != identity || inspection.target != target
            || inspection.properties.IsDefault || inspection.properties.Length > PROPERTY_LIMIT
        ) {
            throw new InvalidDataException("The inspection does not match the requested worker target.");
        }
        return inspection with { fingerprint = Convert.ToHexString(SHA256.HashData(bytes)) };
    }
}

/// <summary>
/// One captured property without an owner, accessor or CLR type.
/// </summary>
/// <param name="name">
/// Exact serialized key.
/// </param>
/// <param name="label">
/// Label supplied by the declaration.
/// </param>
/// <param name="tooltip">
/// Help supplied by the declaration.
/// </param>
/// <param name="isVisible">
/// Worker-evaluated visibility.
/// </param>
/// <param name="minimum">
/// Declared lower bound.
/// </param>
/// <param name="maximum">
/// Declared upper bound.
/// </param>
/// <param name="conditionMembers">
/// Sibling keys that affect visibility.
/// </param>
/// <param name="contracts">
/// Structural value declarations in root-first order.
/// </param>
/// <param name="json">
/// The captured Editor value, or null on capture failure.
/// </param>
/// <param name="unavailableReason">
/// Why a value could not be captured, or an empty string.
/// </param>
/// <param name="readOnlyReason">
/// Why a property cannot be edited in paused Play, or an empty string.
/// </param>
public sealed record ScriptExecutionProperty(
    string name,
    string label,
    string tooltip,
    bool isVisible,
    double? minimum,
    double? maximum,
    ImmutableArray<string> conditionMembers,
    ImmutableArray<ScriptExecutionPropertyContract> contracts,
    string? json,
    string unavailableReason,
    string readOnlyReason
) {
    /// <summary>
    /// Gets whether this readable field can only be changed while simulation is paused.
    /// </summary>
    public bool requiresPause { get; init; }
}

/// <summary>
/// A structural Editor value contract without CLR or serializer state.
/// </summary>
/// <param name="contract">
/// Exact declaration identity.
/// </param>
/// <param name="kind">
/// Named neutral value kind.
/// </param>
/// <param name="elementContract">
/// Element, value or nullable contract.
/// </param>
/// <param name="keyContract">
/// Map key contract.
/// </param>
/// <param name="members">
/// Declared object members.
/// </param>
/// <param name="names">
/// Declared enum labels.
/// </param>
/// <param name="reason">
/// Why the structure is unavailable, if applicable.
/// </param>
public sealed record ScriptExecutionPropertyContract(
    string contract,
    string kind,
    string elementContract,
    string keyContract,
    ImmutableArray<ScriptExecutionPropertyMember> members,
    ImmutableArray<string> names,
    string reason
);

/// <summary>
/// A wire description of a serialized object's member.
/// </summary>
/// <param name="name">
/// Exact member key.
/// </param>
/// <param name="contract">
/// Exact member value contract.
/// </param>
/// <param name="canEncode">
/// Whether the member can be read.
/// </param>
/// <param name="canDecode">
/// Whether the member can be restored.
/// </param>
public sealed record ScriptExecutionPropertyMember(
    string name,
    string contract,
    bool canEncode,
    bool canDecode
);
