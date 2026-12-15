using System;
using System.Threading;
using System.Threading.Tasks;
using Inno.Scene;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    /// <summary>
    /// Moves an authoring component within its owner's attachment order.
    /// </summary>
    /// <param name="target">
    /// The component snapshot at its expected position.
    /// </param>
    /// <param name="index">
    /// The new zero-based attachment index.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The confirmed edit result.
    /// </returns>
    public ValueTask<SceneEditResult> SetComponentIndexAsync(
        SceneObjectSnapshot target,
        int index,
        CancellationToken cancellationToken = default
    ) => SetIndexAsync(target, SceneObjectKind.Component, index, cancellationToken);

    /// <summary>
    /// Moves an authoring system within its scene's display order.
    /// </summary>
    /// <param name="target">
    /// The system snapshot at its expected position.
    /// </param>
    /// <param name="index">
    /// The new zero-based display index.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The confirmed edit result.
    /// </returns>
    public ValueTask<SceneEditResult> SetSystemIndexAsync(
        SceneObjectSnapshot target,
        int index,
        CancellationToken cancellationToken = default
    ) => SetIndexAsync(target, SceneObjectKind.System, index, cancellationToken);

    /// <summary>
    /// Moves an authoring scene within the workspace without activating it.
    /// </summary>
    /// <param name="target">
    /// The scene snapshot at its expected position.
    /// </param>
    /// <param name="index">
    /// The new zero-based workspace index.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels before the owner admits the edit.
    /// </param>
    /// <returns>
    /// The confirmed edit result.
    /// </returns>
    public ValueTask<SceneEditResult> SetSceneIndexAsync(
        SceneObjectSnapshot target,
        int index,
        CancellationToken cancellationToken = default
    ) => SetIndexAsync(target, SceneObjectKind.Scene, index, cancellationToken);

    internal SceneEditResult? CheckIndex(
        SceneObjectSnapshot target,
        SceneObjectKind kind,
        int index
    ) {
        ArgumentNullException.ThrowIfNull(target);
        if (target.kind != kind)
        {
            return new(SceneEditStatus.Rejected, "Select a member of the required kind.");
        }
        SceneEditResult? failure = kind == SceneObjectKind.Scene ? CheckSceneDocument(target) : CheckAuthoringStructure(target);
        if (failure is not null)
        {
            return failure;
        }
        if (m_queries.FindHierarchyTarget(target.reference) is not { } current)
        {
            return new(SceneEditStatus.TargetUnavailable, "The ordered member has retired.");
        }
        if (current.parent != target.parent || current.collectionIndex != target.collectionIndex)
        {
            return new(SceneEditStatus.Conflict, "The member order changed since the snapshot was captured.");
        }
        SceneWorld world = m_workspace.world;
        int count = kind switch
        {
            SceneObjectKind.Scene => world.loadedScenes.Count,
            SceneObjectKind.Component => ResolveLocalTarget<GameComponent>(world, target.reference).gameObject.GetComponents().Count,
            SceneObjectKind.System => ResolveLocalTarget<GameScene>(world, target.scene).GetSystems().Count,
            _ => 0
        };
        return index >= 0 && index < count ? null : new SceneEditResult(SceneEditStatus.Rejected, "The destination index is out of range.");
    }

    private ValueTask<SceneEditResult> SetIndexAsync(
        SceneObjectSnapshot target,
        SceneObjectKind kind,
        int index,
        CancellationToken cancellationToken
    ) {
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromResult(Canceled());
        }
        if (CheckIndex(target, kind, index) is { } failure)
        {
            return ValueTask.FromResult(failure);
        }
        if (target.collectionIndex == index)
        {
            return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.NoChange));
        }
        SceneWorld world = m_workspace.world;
        switch (kind)
        {
            case SceneObjectKind.Scene:
                SetLocalSceneIndex(ResolveLocalTarget<GameScene>(world, target.reference), index);
                break;
            case SceneObjectKind.Component:
                SetLocalComponentIndex(ResolveLocalTarget<GameComponent>(world, target.reference), index);
                break;
            case SceneObjectKind.System:
                SetLocalSystemIndex(
                    ResolveLocalTarget<GameScene>(world, target.scene),
                    ResolveLocalTarget<GameSystem>(world, target.reference),
                    index
                );
                break;
        }
        return ValueTask.FromResult(new SceneEditResult(SceneEditStatus.Applied));
    }
}
