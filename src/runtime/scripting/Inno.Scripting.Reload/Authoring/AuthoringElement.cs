using System;
using System.Collections.Generic;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

/// <summary>
/// Carries the detached state and scalar value projection of a scene contribution.
/// </summary>
/// <param name="typeID">
/// Stable type from the published manifest.
/// </param>
/// <param name="properties">
/// Serialized state, retained byte for byte for read requests.
/// </param>
/// <param name="values">
/// Readable scalar values keyed by serialized member name, encoded as JSON.
/// </param>
public sealed record AuthoringElement(
    Guid typeID,
    byte[] properties,
    IReadOnlyDictionary<string, string> values
) {
    /// <summary>
    /// Gets presentation and diagnostics for conditions evaluated on the restored instance.
    /// </summary>
    public IReadOnlyDictionary<string, AuthoringField>? visibility { get; init; }

    /// <summary>
    /// Gets the script-owned properties requested by the current document, with optional replacement JSON.
    /// A null value requests a read.
    /// </summary>
    public IReadOnlyDictionary<string, string?>? requests { get; init; }

    /// <summary>
    /// Gets the resulting detached property rows, including their converter-defined shapes.
    /// </summary>
    public ScriptExecutionProperty[] projected { get; init; } = [];

    /// <summary>
    /// Gets asset identities and stable types referenced by the proposed properties for owner validation.
    /// </summary>
    public IReadOnlyDictionary<Guid, Guid>? assetTypes { get; init; }
}
