using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Panel.Hierarchy;

[EditorDrop(HierarchyInteractionIDs.C_AREA)]
internal sealed class ReparentGameObjectDropHandler : EditorDrop<GameObject, HierarchyObjectDropTarget>
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor drop status that represents the completed operation.
    /// </returns>
    protected override EditorDropStatus Query(EditorDropContext<GameObject, HierarchyObjectDropTarget> context)
    {
        GameObject[] sources = SelectedSources(context);
        if (sources.Length == 0
            || !context.target.gameObject.isRuntimeValid
            || sources.Contains(context.target.gameObject)
            || !context.interactions.Query(CreateRequest(context, sources)).canExecute
        ) {
            return EditorDropStatus.rejected;
        }
        return EditorDropStatus.Accept(
            context.placement switch
            {
                EditorDropPlacement.Before => EditorDropVisual.InsertBefore,
                EditorDropPlacement.After => EditorDropVisual.InsertAfter,
                _ => EditorDropVisual.Highlight
            }
        );
    }

    /// <summary>
    /// Validates and applies the current editor drag-and-drop interaction atomically.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor drop result that represents the completed operation.
    /// </returns>
    protected override EditorDropResult Drop(EditorDropContext<GameObject, HierarchyObjectDropTarget> context)
    {
        if (!Query(context).canDrop)
        {
            return EditorDropResult.rejected;
        }
        return context.interactions.Execute(CreateRequest(context, SelectedSources(context))).succeeded
               ? EditorDropResult.Accepted(context.source, context.target)
               : EditorDropResult.rejected;
    }

    private static EditorActionRequest CreateRequest(
        EditorDropContext<GameObject, HierarchyObjectDropTarget> context,
        GameObject[] sources
    ) {
        GameObject target = context.target.gameObject;
        Transform? parent = context.placement == EditorDropPlacement.Into ? target.transform : target.transform.parent;
        int? insertionIndex = null;
        if (context.placement != EditorDropPlacement.Into)
        {
            int index = target.transform.siblingIndex;
            index -= sources.Count(
                value => (
                    ReferenceEquals(value.transform.parent, parent)
                    && ReferenceEquals(value.scene, target.scene)
                    && value.transform.siblingIndex < target.transform.siblingIndex
                )
            );
            insertionIndex = context.placement == EditorDropPlacement.After ? index + 1 : index;
        }
        var placement = new SceneObjectMove
        {
            scene = target.scene.identity.persistentID,
            parent = parent?.gameObject.identity.persistentID ?? Guid.Empty,
            index = insertionIndex
        };
        return context.interactions.CreateRequest(
            SceneActionIDs.C_MOVE_GAME_OBJECTS,
            placement,
            sources.Select(value => EditorObjectReference.Capture(value)).ToArray()
        );
    }

    private static GameObject[] SelectedSources(EditorDropContext<GameObject, HierarchyObjectDropTarget> context)
    {
        if (!context.interactions.selection.Contains(context.source))
        {
            return[context.source];
        }
        List<GameObject> values = [];
        context.interactions.selection.CopyTargets(values);
        return values.Count == context.interactions.selection.count ? values.ToArray() : [];
    }
}
