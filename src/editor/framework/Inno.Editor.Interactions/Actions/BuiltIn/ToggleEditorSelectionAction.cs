using System.Collections.Generic;
using Inno.Core.Identity;

namespace Inno.Editor.Interactions;

[EditorAction(
    EditorBuiltInInteractionIDs.C_TOGGLE_SELECTION,
    description = "Adds the targets to the Editor selection or removes them from it."
)]
internal sealed class ToggleEditorSelectionAction : EditorAction<IdentityObject>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<IdentityObject> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        List<IdentityObject> values = [];
        _ = context.interactions.selection.CopyTargets(values);
        if (!values.Remove(context.target))
        {
            values.Add(context.target);
        }
        context.interactions.SetSelection(values, context.interactions.selection.anchor as IdentityObject ?? context.target);
        return EditorActionResult.Success();
    }
}
