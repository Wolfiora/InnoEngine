using Inno.Core.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// Carries ordered property assignments applied by <c>scene/set-properties</c> as one History entry.
/// </summary>
public sealed class ScenePropertyAssignments : ISerializable
{
    /// <summary>
    /// The maximum number of assignments in one request.
    /// </summary>
    public const int C_MAX_ASSIGNMENTS = 256;

    /// <summary>
    /// Gets or sets the assignments, applied in order so earlier ones can reveal conditional properties.
    /// </summary>
    [SerializableProperty]
    public ScenePropertyAssignment[] assignments { get; set; } = [];
}
