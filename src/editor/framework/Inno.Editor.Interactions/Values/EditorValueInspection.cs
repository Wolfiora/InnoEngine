using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Captures a value for inspection without retaining live objects.
/// </summary>
/// <param name="json">
/// The captured value in the Editor value format.
/// </param>
/// <param name="mapKeyCaptions">
/// Dictionary key labels indexed by their declared contract and encoded key. Null labels are unavailable.
/// </param>
/// <param name="isComplete">
/// Whether the snapshot can replace the original value without dropping unencodable dictionary entries.
/// </param>
public sealed record EditorValueInspection(
    string json,
    IReadOnlyDictionary<string, string?> mapKeyCaptions,
    bool isComplete
) {
    /// <summary>
    /// Gets the captured contracts for a converter-defined shape, or null for ordinary declarations.
    /// </summary>
    public IReadOnlyList<EditorActionValueContract>? convertedContracts { get; init; }
}
