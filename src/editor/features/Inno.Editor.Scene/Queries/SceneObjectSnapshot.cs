using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Captures one scene member without retaining the object, its type or its plugin generation.
/// </summary>
public sealed class SceneObjectSnapshot
{
    internal SceneObjectSnapshot(
        EditorObjectReference reference,
        EditorObjectReference scene,
        EditorObjectReference? parent,
        SceneObjectKind kind,
        Guid typeID,
        string typeName,
        string name,
        bool isEditable,
        bool isDirty,
        bool isMissing,
        bool? isEnabled,
        string? tag,
        int? layerIndex,
        int? index,
        ulong hierarchyRevision,
        ulong? elementRevision = null
    ) {
        this.reference = reference;
        this.scene = scene;
        this.parent = parent;
        this.kind = kind;
        this.typeID = typeID;
        this.typeName = typeName;
        this.name = name;
        this.isEditable = isEditable;
        this.isDirty = isDirty;
        this.isMissing = isMissing;
        this.isEnabled = isEnabled;
        this.tag = tag;
        this.layerIndex = layerIndex;
        this.siblingIndex = kind == SceneObjectKind.Object ? index : null;
        this.collectionIndex = kind == SceneObjectKind.Object ? null : index;
        this.hierarchyRevision = hierarchyRevision;
        this.elementRevision = elementRevision;
    }

    /// <summary>
    /// Gets the exact live address and persistent identity to use in an action request.
    /// </summary>
    public EditorObjectReference reference { get; }

    /// <summary>
    /// Gets the owning scene reference; a scene refers to itself.
    /// </summary>
    public EditorObjectReference scene { get; }

    /// <summary>
    /// Gets the parent object, component owner or scene owner; scenes have no parent.
    /// </summary>
    public EditorObjectReference? parent { get; }

    /// <summary>
    /// Gets the member's role in the scene hierarchy.
    /// </summary>
    public SceneObjectKind kind { get; }

    /// <summary>
    /// Gets the declared stable type identity, including the original identity of missing content.
    /// </summary>
    public Guid typeID { get; }

    /// <summary>
    /// Gets the captured qualified display name; names never resolve action targets.
    /// </summary>
    public string typeName { get; }

    /// <summary>
    /// Gets the captured object name, or the type name for a component or system.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// Gets whether the scene allowed authoring when this snapshot was captured.
    /// Individual actions still validate their own requirements at execution time.
    /// </summary>
    public bool isEditable { get; }

    /// <summary>
    /// Gets whether this scene document has unsaved changes. Other members report false.
    /// </summary>
    public bool isDirty { get; }

    /// <summary>
    /// Gets whether the member preserves an unavailable component or system declaration.
    /// </summary>
    public bool isMissing { get; }

    /// <summary>
    /// Gets the local activation flag for an object or the enabled flag for a behavior or system.
    /// Null indicates that this member has no activation control.
    /// </summary>
    public bool? isEnabled { get; }

    /// <summary>
    /// Gets the assigned scene tag for a game object, or null for other members.
    /// </summary>
    public string? tag { get; }

    /// <summary>
    /// Gets the assigned project layer slot for a game object, or null for other members.
    /// </summary>
    public int? layerIndex { get; }

    /// <summary>
    /// Gets the zero-based position of a game object among its siblings, or null for other members.
    /// </summary>
    public int? siblingIndex { get; }

    /// <summary>
    /// Gets the zero-based position of a scene, component or system in its owning collection, or null
    /// if the projection does not publish that order or the member is a game object.
    /// </summary>
    public int? collectionIndex { get; }

    /// <summary>
    /// Gets the owning scene's hierarchy revision when this view was captured.
    /// </summary>
    public ulong hierarchyRevision { get; }

    internal ulong? elementRevision { get; }

    internal SceneObjectSnapshot WithRevision(SceneObjectSnapshot owner)
    {
        if (hierarchyRevision == owner.hierarchyRevision && elementRevision == owner.elementRevision)
        {
            return this;
        }
        return new SceneObjectSnapshot(
            reference,
            scene,
            parent,
            kind,
            typeID,
            typeName,
            name,
            isEditable,
            isDirty,
            isMissing,
            isEnabled,
            tag,
            layerIndex,
            siblingIndex ?? collectionIndex,
            owner.hierarchyRevision,
            owner.elementRevision
        );
    }
}
