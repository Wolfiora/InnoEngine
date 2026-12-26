using System;
using System.Collections.Generic;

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
}
