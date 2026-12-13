using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Assets;

/// <summary>
/// Contains copied importer properties and the source sidecar fingerprint expected by an explicit asset action.
/// </summary>
/// <remarks>
/// Query <c>assets/import-settings</c> by persistent asset identity before staging new property bytes.
/// Execution validates the current importer type and fingerprint before writing. Import failure is reported separately from persistence.
/// </remarks>
public sealed class AssetImportSettingsRequest : ISerializable
{
    /// <summary>
    /// Gets or sets the stable importer settings type identity.
    /// </summary>
    [SerializableProperty]
    public Guid typeID { get; set; } = default;

    /// <summary>
    /// Gets or sets the expected sidecar fingerprint.
    /// </summary>
    [SerializableProperty]
    public string fingerprint { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets caller-owned serialized property bytes.
    /// </summary>
    [SerializableProperty]
    public byte[] data { get; set; } = [];
}
