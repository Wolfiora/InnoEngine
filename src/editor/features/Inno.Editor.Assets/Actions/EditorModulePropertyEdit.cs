using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

/// <summary>
/// Replaces one serialized property on an active Editor module.
/// </summary>
public sealed class EditorModulePropertyEdit : ISerializable
{
    /// <summary>
    /// The action accepting this edit.
    /// </summary>
    public const string ACTION = "editor.module/edit-property";

    /// <summary>
    /// Gets or sets the module's stable identifier.
    /// </summary>
    [SerializableProperty]
    public string module { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the exact serialized property key.
    /// </summary>
    [SerializableProperty]
    public string property { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the revision returned by the configuration inspection.
    /// </summary>
    [SerializableProperty]
    public string revision { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the replacement value in the editor action JSON format.
    /// </summary>
    [SerializableProperty]
    public string json { get; set; } = string.Empty;
}
