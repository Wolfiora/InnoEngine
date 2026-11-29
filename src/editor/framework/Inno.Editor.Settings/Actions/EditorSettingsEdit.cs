using System;
using System.Collections.Generic;
using Inno.Core.Serialization;

namespace Inno.Editor.Settings;

/// <summary>
/// Carries a versioned batch of detached Editor setting objects and explicit reset paths.
/// </summary>
/// <remarks>
/// Execute through SettingsActionIDs.C_APPLY_EDITOR on the workspace thread. Capturing the request copies values through Core Serialization.
/// A changed owner revision or definition generation rejects the batch before persistence.
/// </remarks>
public sealed class EditorSettingsEdit : ISerializable
{
    /// <summary>
    /// Gets or sets the owner revision observed before staging the values.
    /// </summary>
    [SerializableProperty]
    public Guid revision { get; set; } = default;

    /// <summary>
    /// Gets or sets the definition generation observed before staging the values.
    /// </summary>
    [SerializableProperty]
    public long catalogRevision { get; set; } = 0;

    /// <summary>
    /// Gets or sets detached values keyed by their stable settings paths.
    /// </summary>
    [SerializableProperty]
    public Dictionary<string, EditorSettingObject> values { get; set; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets or sets paths whose stored overrides should be removed.
    /// </summary>
    [SerializableProperty]
    public string[] resets { get; set; } = [];
}
