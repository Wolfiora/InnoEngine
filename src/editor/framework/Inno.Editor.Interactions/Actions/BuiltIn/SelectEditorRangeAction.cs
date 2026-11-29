using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Identity;

namespace Inno.Editor.Interactions;

[EditorAction(
    EditorBuiltInInteractionIDs.C_SELECT_RANGE,
    description = "Extends the Editor selection to a contiguous range ending at the target."
)]
internal sealed class SelectEditorRangeAction : EditorAction<IdentityObject, EditorSelectionRange>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<IdentityObject, EditorSelectionRange> context)
    {
        EditorSelectionRange range = context.argument;
        bool valid = range.anchorIndex >= 0 && range.anchorIndex < context.targets.Count
                     && range.endpointIndex >= 0 && range.endpointIndex < context.targets.Count
                     && context.targets.All(static value => value is IdentityObject);
        return valid ? EditorActionAvailability.available : EditorActionAvailability.Unavailable("Invalid selection range.");
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<IdentityObject, EditorSelectionRange> context)
    {
        EditorSelectionRange range = context.argument;
        if (context.interactions.selection.version != range.selectionVersion)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "Selection changed after this range was captured.");
        }
        context.cancellationToken.ThrowIfCancellationRequested();
        IdentityObject target = (IdentityObject)context.targets[range.endpointIndex];
        IdentityObject anchor = (IdentityObject)context.targets[range.anchorIndex];
        List<IdentityObject> values = [];
        if (range.additive)
        {
            _ = context.interactions.selection.CopyTargets(values);
        }
        var included = new HashSet<IdentityObject>(values, ReferenceEqualityComparer.Instance);
        int first = Math.Min(range.anchorIndex, range.endpointIndex);
        int last = Math.Max(range.anchorIndex, range.endpointIndex);
        for (int index = first; index <= last; index++)
        {
            IdentityObject value = (IdentityObject)context.targets[index];
            if (!ReferenceEquals(value, target) && included.Add(value))
            {
                values.Add(value);
            }
        }
        _ = values.Remove(target);
        values.Add(target);
        context.interactions.SetSelection(values, anchor);
        return EditorActionResult.Success();
    }
}
