using System;
using System.Text.Json.Serialization;

namespace Inno.Editor.Scene;

/// <summary>
/// An independently sampled property. Read its declared type with Get and refresh after a successful write.
/// </summary>
public sealed class SceneField
{
    [JsonConstructor]
    internal SceneField(
        SceneTarget target,
        string name,
        string label,
        bool canWrite,
        bool projected,
        string reason,
        string contract,
        string? value
    ) {
        this.target = target;
        this.name = name;
        this.label = label;
        this.canWrite = canWrite;
        this.projected = projected;
        this.reason = reason;
        this.contract = contract;
        this.value = value;
    }

    /// <summary>
    /// Gets the exact property owner.
    /// </summary>
    public SceneTarget target { get; }

    /// <summary>
    /// Gets the declared property key.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// Gets the Inspector caption.
    /// </summary>
    public string label { get; }

    /// <summary>
    /// Gets whether this sample contains a value.
    /// </summary>
    public bool canRead => value is not null;

    /// <summary>
    /// Gets whether edits are allowed in the sampled mode.
    /// </summary>
    public bool canWrite { get; }

    /// <summary>
    /// Gets the reason for a missing or read-only value, if available.
    /// </summary>
    public string reason { get; }

    /// <summary>
    /// Decodes the sampled value without accessing a live scene object.
    /// </summary>
    /// <typeparam name="T">
    /// The declared property type.
    /// </typeparam>
    /// <returns>
    /// An independent value.
    /// </returns>
    public T Get<T>()
    {
        if (value is null || client is null) throw new InvalidOperationException(reason);
        return client.Decode<T>(value);
    }

    [JsonInclude]
    internal bool projected { get; }

    [JsonInclude]
    internal string contract { get; }

    [JsonInclude]
    internal string? value { get; }

    internal SceneAuthoringClient? client { get; set; }
    internal SceneSelectionMatch? selection { get; set; }
}
