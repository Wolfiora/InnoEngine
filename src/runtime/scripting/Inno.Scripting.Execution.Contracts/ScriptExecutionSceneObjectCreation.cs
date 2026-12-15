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
/// <param name="tag">
/// The normalized object tag.
/// </param>
/// <param name="layer">
/// The layer slot validated by the scene owner.
/// </param>
public readonly record struct ScriptExecutionSceneObjectCreation(
    string name,
    float x,
    float y,
    float z,
    string tag,
    int layer
) {
    /// <summary>
    /// Gets whether the initial state is valid for submission.
    /// </summary>
    [JsonIgnore]
    public bool isValid
        => !string.IsNullOrWhiteSpace(name) && name.Length <= ScriptExecutionSceneMetadataChange.NAME_LIMIT
           && ScriptExecutionSceneMetadataChange.IsTag(tag) && layer >= 0
           && float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);
}
