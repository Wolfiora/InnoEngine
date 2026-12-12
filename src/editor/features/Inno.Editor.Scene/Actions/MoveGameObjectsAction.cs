using System;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.MOVE_GAME_OBJECTS,
    transactional = true,
    description = "Reparents or reorders the target game objects, including moves between scenes."
)]
internal sealed class MoveGameObjectsAction(
    SceneEdits edits,
    IEditorSceneWorkspace workspace
) : EditorAction<GameObject, SceneObjectMove>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, SceneObjectMove> context)
    {
        GameObject[] sources = Sources(context);
        if (sources.Length == 0 || sources.Any(value => !value.isRuntimeValid || !edits.CanEdit(value)))
        {
            return EditorActionAvailability.Unavailable("Select one or more editable objects to move.");
        }
        if (context.argument.index is < 0)
        {
            return EditorActionAvailability.Unavailable("The insertion index cannot be negative.");
        }
        if (!TryResolve(context.argument, out GameScene? scene, out GameObject? parent))
        {
            return EditorActionAvailability.Unavailable("The destination scene or parent is not an editable loaded object.");
        }
        if (context.argument.expectedHierarchyRevision is ulong revision && revision != scene.hierarchyRevision)
        {
            return EditorActionAvailability.Unavailable("The destination hierarchy changed. Choose the move again.");
        }
        for (Transform? ancestor = parent?.transform; ancestor is not null; ancestor = ancestor.parent)
        {
            if (sources.Contains(ancestor.gameObject))
            {
                return EditorActionAvailability.Unavailable("A selection cannot be moved beneath itself.");
            }
        }
        return EditorActionAvailability.available;
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, SceneObjectMove> context)
    {
        GameObject[] sources = Sources(context);
        if (!TryResolve(context.argument, out GameScene? scene, out GameObject? parent))
        {
            return EditorActionResult.Failure(EditorActionStatus.TargetUnavailable, "The destination is no longer available.");
        }
        if (context.argument.expectedHierarchyRevision is ulong revision && revision != scene.hierarchyRevision)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.TargetUnavailable,
                "The destination hierarchy changed. Choose the move again."
            );
        }
        edits.MoveGameObjects(sources, scene, parent, context.argument.index ?? int.MaxValue);
        return EditorActionResult.Success(sources.Select(value => EditorObjectReference.Capture(value)).ToArray());
    }

    private bool TryResolve(
        SceneObjectMove placement,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out GameScene? scene,
        out GameObject? parent
    ) {
        parent = null;
        scene = workspace.scenes.FirstOrDefault(
            value => value is { isLoaded: true, isDestroyed: false } && value.identity.persistentID == placement.scene
        );
        if (scene is null || !edits.CanEdit(scene))
        {
            scene = null;
            return false;
        }
        if (placement.parent == Guid.Empty)
        {
            return true;
        }
        GameScene owner = scene;
        parent = owner.GetObjects().FirstOrDefault(
            value => value.isRuntimeValid && value.identity.persistentID == placement.parent && ReferenceEquals(value.scene, owner)
        );
        if (parent is null)
        {
            scene = null;
            return false;
        }
        return true;
    }

    private static GameObject[] Sources(EditorActionContext<GameObject, SceneObjectMove> context)
    {
        GameObject[] sources = context.targets.OfType<GameObject>().ToArray();
        return sources.Length == context.targets.Count ? sources : [];
    }
}
