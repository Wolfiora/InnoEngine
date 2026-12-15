using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Scene.Layers;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

/// <summary>
/// Groups a typed edit and its preconditions against an exact scene target.
/// </summary>
/// <remarks>
/// Build and submit on the Editor thread. Each batch accepts one operation, which may include
/// several fields or move several roots. Empty and mixed batches are refused before mutation.
/// </remarks>
public sealed class SceneEditBatch
{
    /// <summary>
    /// Captures the target or hierarchy destination and its observed preconditions.
    /// </summary>
    /// <param name="destination">
    /// A detached destination snapshot from the intended world.
    /// </param>
    public SceneEditBatch(SceneObjectSnapshot destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        this.destination = destination;
    }

    /// <summary>
    /// Adds a creation and returns its batch-local reference for initialization.
    /// </summary>
    /// <returns>
    /// The editable draft. No object exists in the scene until submission succeeds.
    /// </returns>
    public SceneObjectDraft CreateGameObject()
    {
        var draft = new SceneObjectDraft();
        Add(new Creation(draft));
        return draft;
    }

    /// <summary>
    /// Adds an ordered move relative to the captured destination.
    /// </summary>
    /// <param name="targets">
    /// Distinct object snapshots from the destination world. The batch copies the list.
    /// </param>
    /// <param name="placement">
    /// Placement inside the destination or relative to a sibling.
    /// </param>
    /// <param name="index">
    /// Insertion index after removing moving roots. Null appends for inside placement.
    /// </param>
    public void MoveGameObjects(
        IReadOnlyList<SceneObjectSnapshot> targets,
        ScenePlacement placement,
        int? index = null
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        SceneObjectSnapshot[] selected = targets.Count > ScriptExecutionSceneEdit.TARGET_LIMIT ? [] : targets.ToArray();
        Add(new Move(selected, placement, index));
    }

    /// <summary>
    /// Replaces the supplied metadata fields together on the captured object or scene.
    /// </summary>
    /// <param name="name">
    /// A new display name, or null to preserve the current name.
    /// </param>
    /// <param name="tag">
    /// A new object tag, or null to preserve the current tag.
    /// </param>
    /// <param name="layer">
    /// A new object layer, or null to preserve the current layer.
    /// </param>
    public void SetMetadata(
        string? name = null,
        string? tag = null,
        GameLayer? layer = null
    ) => Add(new Metadata(new SceneMetadataAssignment(destination, name, tag, layer)));

    /// <summary>
    /// Copies a set of property replacements for the captured target.
    /// </summary>
    /// <param name="assignments">
    /// The property contracts, expected values and replacements.
    /// </param>
    public void SetProperties(IReadOnlyList<ScenePropertyAssignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        Add(new Properties(assignments.Count > ScenePropertyAssignments.MAX_ASSIGNMENTS ? [] : assignments.ToArray()));
    }

    /// <summary>
    /// Sets the captured object's, component's or system's activation flag.
    /// </summary>
    /// <param name="enabled">
    /// The desired activation state.
    /// </param>
    public void SetEnabled(bool enabled) => Add(new Activation(enabled));

    /// <summary>
    /// Removes the captured object and its subtree.
    /// </summary>
    public void DeleteGameObject() => Add(new Deletion());

    /// <summary>
    /// Duplicates the captured object and its subtree.
    /// </summary>
    public void DuplicateGameObject() => Add(new Duplication());

    /// <summary>
    /// Adds a component to an object or a system to a scene using the projected type.
    /// </summary>
    /// <param name="type">
    /// The stable type and element kind returned by SceneQueries.
    /// </param>
    public void AddElement(SceneTypeSnapshot type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Add(new Addition(type.kind, type.typeID));
    }

    /// <summary>
    /// Removes the captured component or system.
    /// </summary>
    public void RemoveElement() => Add(new Removal());

    /// <summary>
    /// Resets the captured authoring component or system.
    /// </summary>
    public void ResetElement() => Add(new Reset());

    /// <summary>
    /// Reorders the captured scene, component or system within its authoring collection.
    /// </summary>
    /// <param name="index">
    /// The zero-based destination index.
    /// </param>
    public void SetIndex(int index) => Add(new Reorder(index));

    internal SceneObjectSnapshot destination { get; }
    internal Operation? operation { get; private set; }

    private void Add(Operation next) => operation = operation is null ? next : new Mixed();

    internal abstract record Operation;

    internal sealed record Mixed : Operation;

    internal sealed record Creation(SceneObjectDraft draft) : Operation;

    internal sealed record Move(
        SceneObjectSnapshot[] targets,
        ScenePlacement placement,
        int? index
    ) : Operation;

    internal sealed record Metadata(SceneMetadataAssignment assignment) : Operation;

    internal sealed record Properties(ScenePropertyAssignment[] assignments) : Operation;

    internal sealed record Activation(bool enabled) : Operation;

    internal sealed record Deletion : Operation;

    internal sealed record Duplication : Operation;

    internal sealed record Addition(
        SceneObjectKind kind,
        Guid typeID
    ) : Operation;

    internal sealed record Removal : Operation;

    internal sealed record Reset : Operation;

    internal sealed record Reorder(int index) : Operation;
}
