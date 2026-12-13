using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.ADD_COMPONENT,
    transactional = true,
    description = "Adds a component of the requested type to the target game objects."
)]
internal sealed class AddComponentCommand(
    SceneEdits edits,
    SceneQueries queries,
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
    protected override EditorActionAvailability Query(EditorActionContext<GameObject, TypeRef> context)
        => Targets(context).Count > 0
           && Targets(context).All(value => value.isRuntimeValid && edits.CanEdit(value))
           && IsAvailable(context.argument)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("Every target must be an editable object and the component type must be available.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<GameObject, TypeRef> context)
        => Targets(context).Count > 0 && IsAvailable(context.argument)
           ? EditorActionPresentation.visible
           : EditorActionPresentation.hidden;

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
        using EditorHistoryTransaction transaction = context.history.BeginTransaction("Add Components");
        List<EditorObjectReference> created = [];
        foreach (GameObject target in Targets(context))
        {
            GameComponent component = queries.FindDeclaration(context.argument, SceneObjectKind.Component) is { } declaration
                                      ? edits.AddSerializedComponent(target, declaration)
                                      : edits.AddComponent(target, context.argument.Resolve(types));
            created.Add(EditorObjectReference.Capture(component));
        }
        transaction.Commit();
        return EditorActionResult.Success(created.ToArray());
    }

    private bool IsAvailable(TypeRef type)
        => type.IsValid(types) || queries.FindDeclaration(type, SceneObjectKind.Component) is not null;

    private static IReadOnlyList<GameObject> Targets(EditorActionContext<GameObject, TypeRef> context)
        => context.targets.All(static target => target is GameObject) ? context.targets.Cast<GameObject>().ToArray() : [];
}
