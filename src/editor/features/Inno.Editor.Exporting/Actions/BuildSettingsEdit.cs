using Inno.Build;
using Inno.Core.Serialization;

namespace Inno.Editor.Exporting;

/// <summary>
/// Carries detached build defaults and the document captured before staging began.
/// </summary>
[GenerateSerializationConverter]
public sealed class BuildSettingsEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the expected document bytes; execution rejects a changed baseline.
    /// </summary>
    [SerializableProperty]
    public byte[] expectedDocument { get; set; } = [];

    /// <summary>
    /// Gets or sets complete detached defaults, copied when the action request is created.
    /// </summary>
    [SerializableProperty]
    public BuildSettings value { get; set; } = new();
}
