using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene.Layers;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

/// <summary>
/// Groups a typed edit and its preconditions against an exact scene target.
/// </summary>
/// <remarks>
/// Build and submit on the Editor thread. An object metadata change can include one activation
/// in either order. The owner validates both before applying metadata and then activation.
/// Other supported groups include property replacements, initialized creation and ordered moves.
/// Empty or incompatible combinations are refused before mutation.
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
        Add(new Creation(destination, draft));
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
        Add(new Move(destination, selected, placement, index));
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
    ) => Add(new Metadata([new SceneMetadataAssignment(destination, name, tag, layer)], "Set Scene Metadata"));

    /// <summary>
    /// Appends property replacements for the captured target in submission order.
    /// All calls share one assignment limit, execution request and History entry.
    /// An empty group or an exceeded limit invalidates the whole batch.
    /// </summary>
    /// <param name="assignments">
    /// The property contracts, expected values and replacements.
    /// </param>
    public void SetProperties(IReadOnlyList<ScenePropertyAssignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        IReadOnlyList<ScenePropertyAssignment> previous = (operation as Properties)?.assignments ?? [];
        if (operation is not (null or Properties) || assignments.Count == 0
            || assignments.Count > ScenePropertyAssignments.MAX_ASSIGNMENTS - previous.Count
        ) {
            operation = new Invalid();
            return;
        }
        operation = new Properties([destination], [.. previous, .. assignments], null);
    }

    /// <summary>
    /// Copies transform channels to apply together against the captured hierarchy revision.
    /// </summary>
    /// <param name="assignment">
    /// The replacement channels. Paused Play supports local coordinates only.
    /// </param>
    public void SetTransform(SceneTransformAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        var channels = new SceneTransformAssignment
        {
            expectedHierarchyRevision = assignment.expectedHierarchyRevision,
            expectedLocalPosition = assignment.expectedLocalPosition,
            position = assignment.position,
            rotation = assignment.rotation,
            scale = assignment.scale,
            worldSpace = assignment.worldSpace
        };
        Add(new TransformChange(destination, channels, Guid.Empty));
    }

    /// <summary>
    /// Sets the captured object's, component's or system's activation flag.
    /// </summary>
    /// <param name="enabled">
    /// The desired activation state.
    /// </param>
    public void SetEnabled(bool enabled) => Add(new Activation([destination], enabled));

    /// <summary>
    /// Removes the captured object and its subtree.
    /// </summary>
    public void DeleteGameObject() => Add(new Deletion([destination]));

    /// <summary>
    /// Duplicates the captured object and its subtree.
    /// </summary>
    public void DuplicateGameObject() => Add(new Duplication([destination]));

    /// <summary>
    /// Adds a component to an object or a system to a scene using the projected type.
    /// </summary>
    /// <param name="type">
    /// The stable type and element kind returned by SceneQueries.
    /// </param>
    public void AddElement(SceneTypeSnapshot type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Add(new Addition([destination], type.kind, type.typeID));
    }

    /// <summary>
    /// Removes the captured component or system.
    /// </summary>
    public void RemoveElement() => Add(isElement ? new Removal([destination], destination.kind) : new Invalid());

    /// <summary>
    /// Resets the captured authoring component or system.
    /// </summary>
    public void ResetElement() => Add(isElement ? new Reset([destination], destination.kind) : new Invalid());

    /// <summary>
    /// Reorders the captured scene, component or system within its authoring collection.
    /// </summary>
    /// <param name="index">
    /// The zero-based destination index.
    /// </param>
    public void SetIndex(int index) => Add(new Reorder(destination, destination.kind, index));

    internal Operation? operation { get; private set; }

    private SceneObjectSnapshot destination { get; }

    private bool isElement => destination.kind is SceneObjectKind.Component or SceneObjectKind.System;

    private void Add(Operation next)
        => operation = (operation, next) switch
    {
        (null, _) => next,
        (Metadata metadata, Activation activation) => Combine(metadata, activation),
        (Activation activation, Metadata metadata) => Combine(metadata, activation),
        _ => new Invalid()
    };

    private static Operation Combine(
        Metadata metadata,
        Activation activation
    ) => metadata.assignments is [{ active: null } assignment]
         ? new Metadata([assignment with { active = activation.enabled }], "Change Game Object")
         : new Invalid();

    internal abstract record Operation;

    internal sealed record Invalid : Operation;

    internal sealed record Creation(
        SceneObjectSnapshot destination,
        SceneObjectDraft draft
    ) : Operation;

    internal sealed record Move(
        SceneObjectSnapshot destination,
        SceneObjectSnapshot[] targets,
        ScenePlacement placement,
        int? index
    ) : Operation;

    internal sealed record Metadata(
        IReadOnlyList<SceneMetadataAssignment> assignments,
        string historyName
    ) : Operation;

    internal sealed record Properties(
        IReadOnlyList<SceneObjectSnapshot> targets,
        IReadOnlyList<ScenePropertyAssignment> assignments,
        string? mergeKey
    ) : Operation;

    internal sealed record TransformChange(
        SceneObjectSnapshot target,
        SceneTransformAssignment assignment,
        Guid operationID
    ) : Operation;

    internal sealed record SingleProperty(
        IReadOnlyList<EditorObjectReference> targets,
        ScenePropertyAssignment assignment,
        string? mergeKey
    ) : Operation;

    internal sealed record AnimationParameter(
        EditorObjectReference reference,
        AnimationPlaybackParameterEdit change
    ) : Operation;

    internal sealed record ComponentCopy(
        SceneObjectSnapshot source,
        IReadOnlyList<SceneObjectSnapshot> destinations
    ) : Operation;

    internal sealed record Activation(
        IReadOnlyList<SceneObjectSnapshot> targets,
        bool enabled
    ) : Operation;

    internal sealed record Deletion(IReadOnlyList<SceneObjectSnapshot> targets) : Operation;

    internal sealed record Duplication(IReadOnlyList<SceneObjectSnapshot> targets) : Operation;

    internal sealed record Addition(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        Guid typeID
    ) : Operation;

    internal sealed record Removal(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind
    ) : Operation;

    internal sealed record Reset(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind
    ) : Operation;

    internal sealed record Reorder(
        SceneObjectSnapshot target,
        SceneObjectKind kind,
        int index
    ) : Operation;
}
