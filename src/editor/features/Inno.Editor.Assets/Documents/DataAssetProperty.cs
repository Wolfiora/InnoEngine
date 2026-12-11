using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

/// <summary>
/// A serialized data asset field presented without borrowing its extension instance.
/// </summary>
/// <param name="name">
/// The serialized property key.
/// </param>
/// <param name="canWrite">
/// Whether the property accepts edits.
/// </param>
/// <param name="contracts">
/// The root and referenced value contracts.
/// </param>
/// <param name="json">
/// The detached value, or null if unavailable.
/// </param>
/// <param name="error">
/// The diagnostic for an unavailable value.
/// </param>
public sealed record DataAssetProperty(
    string name,
    bool canWrite,
    IReadOnlyList<EditorActionValueContract> contracts,
    string? json,
    string error
) {
    /// <summary>
    /// Gets detached display metadata for a captured value.
    /// </summary>
    [Inno.Scripting.Api.ScriptingApiIgnore]
    public EditorValueInspection? captured { get; init; }
}
