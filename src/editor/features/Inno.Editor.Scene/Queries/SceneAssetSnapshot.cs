using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Describes one cataloged asset that scene properties can reference, without loading or retaining it.
/// </summary>
public sealed class SceneAssetSnapshot
{
    internal SceneAssetSnapshot(
        string path,
        Guid persistentID,
        Guid typeID,
        string typeName,
        string reference,
        EditorObjectReference? target
    ) {
        this.path = path;
        this.persistentID = persistentID;
        this.typeID = typeID;
        this.typeName = typeName;
        this.reference = reference;
        this.target = target;
    }

    /// <summary>
    /// Gets the captured source path for display and discovery, not identity.
    /// </summary>
    public string path { get; }

    /// <summary>
    /// Gets the persistent asset identity stored in the asset metadata.
    /// </summary>
    public Guid persistentID { get; }

    /// <summary>
    /// Gets the stable identity of the asset's concrete type.
    /// </summary>
    public Guid typeID { get; }

    /// <summary>
    /// Gets the captured qualified type name for display and discovery, not activation by name.
    /// </summary>
    public string typeName { get; }

    /// <summary>
    /// Gets the asset reference token accepted as a JSON string value by a compatible scene property assignment.
    /// </summary>
    public string reference { get; }

    /// <summary>
    /// Gets the live action target for opening a scene asset in the current Editor session, if available.
    /// </summary>
    public EditorObjectReference? target { get; }
}
