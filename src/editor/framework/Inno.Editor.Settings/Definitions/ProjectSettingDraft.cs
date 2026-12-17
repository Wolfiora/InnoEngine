using System;
using Inno.Core.Serialization;

namespace Inno.Editor.Settings;

/// <summary>
/// Holds a detached project setting owned by an isolated authoring generation.
/// </summary>
public sealed class ProjectSettingDraft : ISerializable
{
    internal ProjectSettingDraft(
        Guid typeID,
        byte[] data
    ) {
        this.typeID = typeID;
        this.data = data.AsSpan().ToArray();
    }

    /// <summary>
    /// Gets the stable type identity resolved by the current worker.
    /// </summary>
    public Guid typeID { get; }

    /// <summary>
    /// Gets this draft's identity, shared until a reset, successful apply or window closure.
    /// </summary>
    public Guid id { get; } = Guid.NewGuid();

    /// <summary>
    /// Gets the current request version for this draft, shared by all of its sections.
    /// </summary>
    public Guid revision { get; private set; } = Guid.NewGuid();

    /// <summary>
    /// Gets the detached property bytes staged for the next settings transaction.
    /// </summary>
    [SerializableProperty]
    public byte[] data { get; private set; }

    /// <summary>
    /// Updates this draft only when the worker response still matches the displayed version.
    /// </summary>
    /// <param name="expected">
    /// Version submitted with the editing request.
    /// </param>
    /// <param name="replacement">
    /// Serialized properties returned by the editor.
    /// </param>
    /// <returns>
    /// True when this request changed the current draft.
    /// </returns>
    public bool Replace(
        Guid expected,
        byte[] replacement
    ) {
        ArgumentNullException.ThrowIfNull(replacement);
        if (revision != expected || data.AsSpan().SequenceEqual(replacement))
        {
            return false;
        }
        data = replacement.AsSpan().ToArray();
        revision = Guid.NewGuid();
        return true;
    }
}
