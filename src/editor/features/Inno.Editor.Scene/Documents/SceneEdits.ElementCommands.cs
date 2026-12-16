using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Execution;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Adds a component to the captured authoring or paused Play object.
    /// </summary>
    /// <param name="owner">
    /// The object snapshot returned by SceneQueries.
    /// </param>
    /// <param name="type">
    /// The stable identity of the component type.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The edit outcome and the exact new component reference on success.
    /// </returns>
    public ValueTask<SceneEditResult> AddComponentAsync(
        SceneObjectSnapshot owner,
        TypeRef type,
        CancellationToken cancellationToken = default
    ) => AddElementsAsync([owner], SceneObjectKind.Component, type, cancellationToken);

    /// <summary>
    /// Adds a system to the captured authoring or paused Play scene.
    /// </summary>
    /// <param name="scene">
    /// The scene snapshot returned by SceneQueries.
    /// </param>
    /// <param name="type">
    /// The stable identity of the system type.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The edit outcome and the exact new system reference on success.
    /// </returns>
    public ValueTask<SceneEditResult> AddSystemAsync(
        SceneObjectSnapshot scene,
        TypeRef type,
        CancellationToken cancellationToken = default
    ) => AddElementsAsync([scene], SceneObjectKind.System, type, cancellationToken);

    /// <summary>
    /// Removes the captured component, except for Transform.
    /// </summary>
    /// <param name="component">
    /// The component snapshot returned by SceneQueries.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome of removing the exact captured component.
    /// </returns>
    public ValueTask<SceneEditResult> RemoveComponentAsync(
        SceneObjectSnapshot component,
        CancellationToken cancellationToken = default
    ) => RemoveElementsAsync([component], SceneObjectKind.Component, cancellationToken);

    /// <summary>
    /// Removes the captured system from its authoring or paused Play scene.
    /// </summary>
    /// <param name="system">
    /// The system snapshot returned by SceneQueries.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome of removing the exact captured system.
    /// </returns>
    public ValueTask<SceneEditResult> RemoveSystemAsync(
        SceneObjectSnapshot system,
        CancellationToken cancellationToken = default
    ) => RemoveElementsAsync([system], SceneObjectKind.System, cancellationToken);

    /// <summary>
    /// Resets the captured authoring components in one History transaction.
    /// </summary>
    /// <param name="components">
    /// Distinct component snapshots returned by SceneQueries.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome of resetting the exact components.
    /// </returns>
    public ValueTask<SceneEditResult> ResetComponentsAsync(
        IReadOnlyList<SceneObjectSnapshot> components,
        CancellationToken cancellationToken = default
    ) => SubmitAsync(new SceneEditBatch.Reset(components, SceneObjectKind.Component), cancellationToken);

    /// <summary>
    /// Resets the captured authoring systems in one History transaction.
    /// </summary>
    /// <param name="systems">
    /// Distinct system snapshots returned by SceneQueries.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The outcome of resetting the exact systems.
    /// </returns>
    public ValueTask<SceneEditResult> ResetSystemsAsync(
        IReadOnlyList<SceneObjectSnapshot> systems,
        CancellationToken cancellationToken = default
    ) => SubmitAsync(new SceneEditBatch.Reset(systems, SceneObjectKind.System), cancellationToken);

    internal SceneEditResult? CheckResetElements(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind
    ) {
        if (CheckAuthoringTargets(targets, kind) is { } failure)
        {
            return failure;
        }
        foreach (SceneObjectSnapshot target in targets)
        {
            if (target.isMissing)
            {
                return new(SceneEditStatus.Rejected, "A missing element cannot be reset.");
            }
        }
        return null;
    }

    internal SceneEditResult? CheckAddElements(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        TypeRef type
    ) => targets.Count > 0 && PlayOwnerFor(targets[0].reference) is { } remote
         ? PreparePlayElement(remote, targets, kind, type, remove: false, out _)
         : PrepareAddElements(targets, kind, type, out _, out _);

    internal SceneEditResult? CheckRemoveElements(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind
    ) {
        if (targets.Count > 0 && PlayOwnerFor(targets[0].reference) is { } remote)
        {
            return PreparePlayElement(remote, targets, kind, default, remove: true, out _);
        }
        if (CheckAuthoringTargets(targets, kind) is { } failure)
        {
            return failure;
        }
        if (kind == SceneObjectKind.Component)
        {
            foreach (SceneObjectSnapshot target in targets)
            {
                if (m_workspace.types.TryResolve(new TypeRef(target.typeID), out Type? type) && type == typeof(Transform))
                {
                    return new(SceneEditStatus.Rejected, "Transform cannot be removed.");
                }
            }
        }
        return null;
    }

    internal ValueTask<SceneEditResult> AddElementsAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        TypeRef type,
        CancellationToken cancellationToken
    ) => SubmitAsync(new SceneEditBatch.Addition(targets, kind, type.stableID), cancellationToken);

    internal ValueTask<SceneEditResult> RemoveElementsAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        CancellationToken cancellationToken
    ) => SubmitAsync(new SceneEditBatch.Removal(targets, kind), cancellationToken);

    private ValueTask<SceneEditResult> ApplyRemovalAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        CancellationToken cancellationToken
    ) {
        if (targets.Count > 0 && PlayOwnerFor(targets[0].reference) is { } remote)
        {
            return SubmitPlayElementAsync(remote, targets, kind, default, remove: true, cancellationToken);
        }
        if (CheckRemoveElements(targets, kind) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }

        bool component = kind == SceneObjectKind.Component;
        SceneWorld world = m_workspace.world;
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(
            component ? "Remove Components" : "Remove Systems"
        );
        foreach (SceneObjectSnapshot target in targets)
        {
            bool removed = component
                           ? RemoveComponent(ResolveLocalTarget<GameComponent>(world, target.reference))
                           : RemoveSystem(ResolveLocalTarget<GameSystem>(world, target.reference));
            if (!removed)
            {
                return ValueTask.FromResult(
                    new SceneEditResult(SceneEditStatus.TargetUnavailable, "A selected element retired during removal.")
                );
            }
        }
        transaction.Commit();
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied));
    }

    private ValueTask<SceneEditResult> ApplyAdditionAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        TypeRef type,
        CancellationToken cancellationToken
    ) {
        if (targets.Count > 0 && PlayOwnerFor(targets[0].reference) is { } remote)
        {
            return SubmitPlayElementAsync(remote, targets, kind, type, remove: false, cancellationToken);
        }
        if (PrepareAddElements(targets, kind, type, out AuthoringType? declaration, out Type? runtimeType) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }

        bool component = kind == SceneObjectKind.Component;
        var created = new EditorObjectReference[targets.Count];
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(component ? "Add Components" : "Add Systems");
        for (int index = 0; index < targets.Count; index++)
        {
            SceneWorld world = m_workspace.world;
            EditorObjectReference reference = targets[index].reference;
            EngineObject element;
            if (component)
            {
                GameObject owner = ResolveLocalTarget<GameObject>(world, reference);
                element = declaration is not null ? AddSerializedComponent(owner, declaration) : AddComponent(owner, runtimeType!);
            }
            else
            {
                GameScene scene = ResolveLocalTarget<GameScene>(world, reference);
                element = declaration is not null ? AddSerializedSystem(scene, declaration) : AddSystem(scene, runtimeType!);
            }
            created[index] = EditorObjectReference.Capture(element);
        }
        transaction.Commit();
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied) { createdObjects = Array.AsReadOnly(created) });
    }

    private ValueTask<SceneEditResult> ApplyResetAsync(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        if (CheckResetElements(targets, kind) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        bool component = kind == SceneObjectKind.Component;
        SceneWorld world = m_workspace.world;
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction(
            component ? "Reset Components" : "Reset Systems"
        );
        bool changed = false;
        foreach (SceneObjectSnapshot target in targets)
        {
            changed |= component
                       ? ResetComponent(ResolveLocalTarget<GameComponent>(world, target.reference))
                       : ResetSystem(ResolveLocalTarget<GameSystem>(world, target.reference));
        }
        transaction.Commit();
        return ValueTask.FromResult(new SceneEditResult(changed ? SceneEditStatus.Applied : SceneEditStatus.NoChange));
    }

    private SceneEditResult? PrepareAddElements(
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        TypeRef type,
        out AuthoringType? declaration,
        out Type? runtimeType
    ) {
        declaration = null;
        runtimeType = null;
        bool component = kind == SceneObjectKind.Component;
        if (CheckAuthoringTargets(targets, component ? SceneObjectKind.Object : SceneObjectKind.Scene) is { } failure)
        {
            return failure;
        }
        declaration = m_queries.FindDeclaration(type, kind);
        if (declaration is not null)
        {
            return null;
        }
        Type baseType = component ? typeof(GameComponent) : typeof(GameSystem);
        return m_workspace.types.TryResolve(type, out runtimeType)
               && runtimeType is { IsAbstract: false, ContainsGenericParameters: false }
               && runtimeType.IsSubclassOf(baseType)
               && runtimeType != typeof(Transform)
               ? null
               : new SceneEditResult(SceneEditStatus.Rejected, "The requested element type is not available for this edit.");
    }

    private SceneEditResult? PreparePlayElement(
        PlaySceneHierarchy remote,
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        TypeRef type,
        bool remove,
        out PlayElementEdit? prepared
    ) {
        prepared = null;
        if (targets.Count != 1)
        {
            return new(SceneEditStatus.Rejected, "Choose one Play element or collection owner.");
        }
        bool component = kind == SceneObjectKind.Component;
        SceneObjectKind ownerKind = component ? SceneObjectKind.Object : SceneObjectKind.Scene;
        SceneObjectSnapshot snapshot = targets[0];
        if (remote.Find(snapshot.reference) is not { } current || current.kind != (remove ? kind : ownerKind))
        {
            return new(SceneEditStatus.TargetUnavailable, "The Play element or collection owner has retired.");
        }
        if (snapshot.scene != current.scene || snapshot.parent != current.parent
            || snapshot.collectionIndex != current.collectionIndex || snapshot.hierarchyRevision != current.hierarchyRevision
            || snapshot.elementRevision != current.elementRevision
        ) {
            return HierarchyConflict();
        }
        SceneObjectSnapshot? owner = remove && current.parent is { } parent ? remote.Find(parent) : current;
        if (owner is null || owner.kind != ownerKind || owner.scene != current.scene || !owner.elementRevision.HasValue
            || remote.GetMembers(owner.reference, ownerKind) is not { } members
        ) {
            return new(SceneEditStatus.TargetUnavailable, "The Play element's collection owner has retired.");
        }
        Guid transformID = m_workspace.types.GetTypeRef(typeof(Transform)).stableID;
        Guid typeID = remove ? current.typeID : type.stableID;
        if (typeID == Guid.Empty || typeID == transformID || current.isMissing)
        {
            return new(SceneEditStatus.Rejected, "The requested Play element cannot be structurally edited.");
        }
        if (!remove && m_queries.FindDeclaration(type, kind) is null
            && (!m_workspace.types.TryResolve(type, out Type? runtimeType)
                || runtimeType is not { IsAbstract: false, ContainsGenericParameters: false }
                || !runtimeType.IsSubclassOf(component ? typeof(GameComponent) : typeof(GameSystem)))
        ) {
            return new(SceneEditStatus.Rejected, "The requested element type is unavailable.");
        }
        if (remove && current.collectionIndex is null)
        {
            return new(SceneEditStatus.Rejected, "The Play element's position is unavailable.");
        }
        if (CheckOwnerAdmission(owner.reference) is { } failure)
        {
            return failure;
        }
        prepared = new(
            ToWorkerTarget(owner.reference),
            remove ? ToWorkerTarget(current.reference) : null,
            new ScriptExecutionSceneRevision(ToWorkerTarget(owner.scene), owner.hierarchyRevision, owner.elementRevision),
            new ScriptExecutionSceneElementEdit(
                component ? ScriptExecutionSceneElementKind.Component : ScriptExecutionSceneElementKind.System,
                typeID,
                remove ? current.collectionIndex!.Value : members.Count
            )
        );
        return null;
    }

    private ValueTask<SceneEditResult> SubmitPlayElementAsync(
        PlaySceneHierarchy remote,
        IReadOnlyList<SceneObjectSnapshot> targets,
        SceneObjectKind kind,
        TypeRef type,
        bool remove,
        CancellationToken cancellationToken
    ) {
        if (PreparePlayElement(remote, targets, kind, type, remove, out PlayElementEdit? prepared) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        PlayElementEdit edit = prepared!;
        long sequence = remote.NextEditSequence();
        var request = new ScriptExecutionSceneEdit(
            ScriptExecutionSceneEdit.CreateRequestID(sequence),
            sequence,
            remove ? ScriptExecutionSceneEditOperation.RemoveElement : ScriptExecutionSceneEditOperation.AddElement,
            edit.target is { } target ? [edit.owner, target] : [edit.owner],
            [edit.scene],
            element: edit.element
        );
        return SubmitPlayEditAsync(remote, request, (remove ? "Remove " : "Add ") + kind, cancellationToken);
    }

    private sealed record PlayElementEdit(
        ScriptExecutionSceneTarget owner,
        ScriptExecutionSceneTarget? target,
        ScriptExecutionSceneRevision scene,
        ScriptExecutionSceneElementEdit element
    );
}
