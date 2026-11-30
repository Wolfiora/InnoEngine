using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorDrop(HierarchyInteractionIDs.C_AREA)]
internal sealed class MoveGameObjectToSceneDropHandler : EditorDrop<GameObject, HierarchySceneDropTarget>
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
    protected override EditorDropStatus Query(EditorDropContext<GameObject, HierarchySceneDropTarget> context)
    {
        GameObject[] sources = SelectedSources(context);
        return sources.Length > 0 && context.interactions.Query(CreateRequest(context, sources)).canExecute
               ? EditorDropStatus.Accept()
               : EditorDropStatus.rejected;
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
    protected override EditorDropResult Drop(EditorDropContext<GameObject, HierarchySceneDropTarget> context)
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
        EditorDropContext<GameObject, HierarchySceneDropTarget> context,
        GameObject[] sources
    ) => context.interactions.CreateRequest(
        SceneActionIDs.C_MOVE_GAME_OBJECTS,
        new SceneObjectMove { scene = context.target.scene.identity.persistentID },
        sources.Select(value => EditorObjectReference.Capture(value)).ToArray()
    );

    private static GameObject[] SelectedSources(EditorDropContext<GameObject, HierarchySceneDropTarget> context)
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
