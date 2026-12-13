using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

[EditorDrop("Hierarchy")]
internal sealed class HierarchyObjectDrop : EditorDrop<GameObject, EngineObject>
{
    /// <inheritdoc/>
    protected override EditorDropStatus Query(EditorDropContext<GameObject, EngineObject> context)
    {
        EditorActionRequest? request = CreateRequest(context);
        if (request is null || !context.interactions.Query(request).canExecute)
        {
            return new EditorDropStatus(false, EditorDropVisual.None);
        }
        return new EditorDropStatus(
            true,
            context.placement switch
            {
                EditorDropPlacement.Before => EditorDropVisual.InsertBefore,
                EditorDropPlacement.After => EditorDropVisual.InsertAfter,
                _ => EditorDropVisual.Highlight
            }
        );
    }

    /// <inheritdoc/>
    protected override EditorDropResult Drop(EditorDropContext<GameObject, EngineObject> context)
    {
        EditorActionRequest? request = CreateRequest(context);
        return request is not null && context.interactions.Execute(request).succeeded
               ? new EditorDropResult(true)
               : new EditorDropResult(false);
    }

    private EditorActionRequest? CreateRequest(EditorDropContext<GameObject, EngineObject> context)
    {
        GameObject? destination = context.target as GameObject;
        GameScene? scene = destination?.scene ?? context.target as GameScene;
        if (scene is null)
        {
            return null;
        }
        IReadOnlyList<EditorObjectReference> targets = context.untyped.data.targets;
        if (targets.Count == 0)
        {
            targets = [new EditorObjectReference(context.source)];
        }
        var move = new SceneObjectMove { scene = scene.identity.persistentID };
        if (context.placement is EditorDropPlacement.Before or EditorDropPlacement.After)
        {
            if (destination is null || targets.Contains(new EditorObjectReference(destination)))
            {
                return null;
            }
            Transform? parent = destination.transform.parent;
            int siblingIndex = destination.transform.siblingIndex;
            int index = siblingIndex;
            foreach (EditorObjectReference target in targets)
            {
                if (!context.interactions.TryResolveIdentity(target.runtimeIdentity, out IdentityObject? source)
                    || source is not GameObject gameObject || gameObject.identity.persistentID != target.persistentID
                ) {
                    return null;
                }
                if (ReferenceEquals(scene, gameObject.scene) && ReferenceEquals(parent, gameObject.transform.parent)
                    && gameObject.transform.siblingIndex < siblingIndex
                ) {
                    index--;
                }
            }
            move.parent = parent?.gameObject.identity.persistentID ?? Guid.Empty;
            move.index = index + (context.placement == EditorDropPlacement.After ? 1 : 0);
        }
        else
        {
            move.parent = destination?.identity.persistentID ?? Guid.Empty;
        }
        return context.interactions.CreateRequest(SceneActionIDs.MOVE_GAME_OBJECTS, move, targets);
    }
}
