using System.Text.Json.Serialization;

namespace Inno.Scripting.Execution;

/// <summary>
/// Initial built-in values for a GameObject created by its scene owner.
/// </summary>
/// <param name="name">
/// The initial display name.
/// </param>
/// <param name="x">
/// The initial local X position.
/// </param>
/// <param name="y">
/// The initial local Y position.
/// </param>
/// <param name="z">
/// The initial local Z position.
/// </param>
public readonly record struct ScriptExecutionSceneObjectCreation(
    string name,
    float x,
    float y,
    float z
) {
    /// <summary>
    /// Gets whether the initial state is valid for submission.
    /// </summary>
    [JsonIgnore]
    public bool isValid
        => !string.IsNullOrWhiteSpace(name) && name.Length <= ScriptExecutionSceneMetadataChange.NAME_LIMIT
           && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);
}
