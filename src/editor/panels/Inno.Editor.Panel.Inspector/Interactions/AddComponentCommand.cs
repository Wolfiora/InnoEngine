using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Panel.Inspector;

[EditorAction(InspectorInteractionIDs.C_ADD_COMPONENT, InspectorInteractionIDs.C_COMPONENT_AREA)]
internal sealed class AddComponentCommand(
    SceneEdits edits,
    TypeCatalog types
) : EditorAction<GameObject, TypeRef>
{
    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionState Query(EditorActionContext<GameObject, TypeRef> context)
        => Targets(context).Count > 0
           && Targets(context).All(value => value.isRuntimeValid && edits.CanEdit(value))
           && context.argument.IsValid(types) ? EditorActionState.enabled : EditorActionState.hidden;

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<GameObject, TypeRef> context)
    {
        using EditorHistoryTransaction transaction = context.interactions.history.BeginTransaction("Add Components");
        List<EditorObjectReference> created = [];
        foreach (GameObject target in Targets(context))
        {
            created.Add(EditorObjectReference.Capture(edits.AddComponent(target, context.argument.Resolve(types))));
        }
        transaction.Commit();
        return EditorActionResult.Success(created.ToArray());
    }

    private static IReadOnlyList<GameObject> Targets(EditorActionContext<GameObject, TypeRef> context)
    {
        if (!context.interactions.selection.Contains(context.target))
        {
            return[context.target];
        }
        List<GameObject> targets = [];
        context.interactions.selection.CopyTargets(targets);
        return targets.Count == context.interactions.selection.count ? targets : [];
    }
}
