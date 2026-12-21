using System.Collections.Generic;
using Inno.Core.Mathematics;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction("scene/interact", description = "Routes a pointer or key event in logical viewport units through the selected tool.")]
internal sealed class InteractSceneAction(SceneQueries queries) : EditorArgumentAction<SceneInteraction>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<SceneInteraction> context)
    {
        SceneInteraction item = context.argument;
        SceneViewport view = queries.GetViewport(item.viewportID);
        if (view.sceneID.GetValueOrDefault() != item.sceneID)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The active scene changed.");
        }
        var input = new EditorSceneInput(
            item.phase,
            new Vector2(item.x, item.y),
            item.pointerID,
            item.device,
            item.button,
            item.buttons,
            new Vector2(item.wheelX, item.wheelY),
            item.key,
            item.modifiers,
            item.repeat
        );
        EditorSceneInputResult result = view.Dispatch(context.clientID, input);
        return EditorActionResult.SuccessWithValues(new Dictionary<string, string>
        {
            ["handled"] = result.handled.ToString(),
            ["capture"] = result.capture.ToString(),
            ["release"] = result.release.ToString(),
            ["focus"] = result.focus.ToString()
        });
    }
}
