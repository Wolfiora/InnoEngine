using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.C_COPY_COMPONENT_VALUES,
    transactional = true,
    description = "Copies every writable serialized value of the first target component onto the remaining targets "
                  + "of the same type as one History entry."
)]
internal sealed class CopyComponentValuesAction(SceneEdits edits) : EditorAction<GameComponent>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<GameComponent> context)
    {
        if (context.targets.Count < 2 || context.targets.Any(static target => target is not GameComponent))
        {
            return EditorActionAvailability.Unavailable("Target the source component first, then one or more destination components.");
        }
        Type type = context.target.GetType();
        GameComponent? mismatch = context.targets.Cast<GameComponent>().FirstOrDefault(target => target.GetType() != type);
        if (mismatch is not null)
        {
            return EditorActionAvailability.Unavailable(
                $"Destination type '{mismatch.GetType().FullName}' differs from source type '{type.FullName}'."
            );
        }
        return context.targets.Skip(1).All(target => edits.CanEdit((GameComponent)target))
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable("Every destination must belong to an editable scene.");
    }

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<GameComponent> context)
    {
        context.cancellationToken.ThrowIfCancellationRequested();
        GameComponent[] destinations = context.targets.Skip(1).Cast<GameComponent>().ToArray();
        int changed = edits.CopyComponentValues(context.target, destinations);
        return EditorActionResult.SuccessWithValues(
            new Dictionary<string, string> { ["changed"] = changed.ToString(CultureInfo.InvariantCulture) },
            destinations.Select(EditorObjectReference.Capture).ToArray()
        );
    }
}
