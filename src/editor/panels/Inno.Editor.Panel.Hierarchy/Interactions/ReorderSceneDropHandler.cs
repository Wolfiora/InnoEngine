using System;
using System.Collections.Generic;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Panel.Hierarchy;

[EditorDrop(HierarchyInteractionIDs.C_AREA)]
internal sealed class ReorderSceneDropHandler(IEditorSceneWorkspace workspace) : EditorDrop<GameScene, HierarchySceneDropTarget>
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
    protected override EditorDropStatus Query(EditorDropContext<GameScene, HierarchySceneDropTarget> context)
    {
        GameScene source = context.source;
        GameScene target = context.target.scene;
        if (ReferenceEquals(source, target) || !source.isLoaded || !target.isLoaded)
        {
            return EditorDropStatus.rejected;
        }
        return EditorDropStatus.Accept(
            context.placement == EditorDropPlacement.After
            ? EditorDropVisual.InsertAfter
            : EditorDropVisual.InsertBefore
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
    protected override EditorDropResult Drop(EditorDropContext<GameScene, HierarchySceneDropTarget> context)
    {
        GameScene source = context.source;
        GameScene target = context.target.scene;
        int sourceIndex = IndexOf(workspace.scenes, source);
        int targetIndex = IndexOf(workspace.scenes, target);
        int insertionIndex = targetIndex + (context.placement == EditorDropPlacement.After ? 1 : 0);
        if (sourceIndex < insertionIndex)
        {
            insertionIndex--;
        }
        EditorActionRequest request = context.interactions.CreateRequest(
            SceneActionIDs.C_SET_SCENE_INDEX,
            insertionIndex,
            [EditorObjectReference.Capture(source)]
        );
        if (!context.interactions.Execute(request).succeeded)
        {
            return EditorDropResult.rejected;
        }
        _ = context.interactions.For(context.area, source).Select();
        return EditorDropResult.Accepted(source);
    }

    private static int IndexOf(
        IReadOnlyList<GameScene> scenes,
        GameScene scene
    ) {
        for (int index = 0; index < scenes.Count; index++)
        {
            if (ReferenceEquals(scenes[index], scene))
            {
                return index;
            }
        }
        throw new InvalidOperationException("Only a loaded scene can be reordered.");
    }
}
