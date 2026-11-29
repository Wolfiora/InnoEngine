using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Editor.Settings;

/// <summary>
/// Carries neutral project setting candidates tied to one effective owner revision.
/// </summary>
public sealed class ProjectSettingsEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the non-persistent project settings owner identity.
    /// </summary>
    [SerializableProperty]
    public Guid ownerID { get; set; } = default;

    /// <summary>
    /// Gets or sets the effective revision observed before staging the candidates.
    /// </summary>
    [SerializableProperty]
    public long revision { get; set; } = 0;

    /// <summary>
    /// Gets or sets copied complete-property bytes keyed by stable setting protocol identity.
    /// </summary>
    [SerializableProperty]
    public Dictionary<string, byte[]> values { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets or sets identities whose project overrides should be removed.
    /// </summary>
    [SerializableProperty]
    public string[] resets { get; set; } = [];
}
