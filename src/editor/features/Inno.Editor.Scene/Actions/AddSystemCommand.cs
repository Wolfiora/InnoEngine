using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    SceneActionIDs.ADD_SYSTEM,
    transactional = true,
    description = "Adds a game system of the requested type to the target scene."
)]
internal sealed class AddSystemCommand(
    SceneEdits edits,
    SceneQueries queries,
    TypeCatalog types
) : EditorAction<GameScene, TypeRef>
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
    protected override EditorActionAvailability Query(EditorActionContext<GameScene, TypeRef> context)
        => context.target.isLoaded && IsAvailable(context.argument)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The scene must be loaded and the system type must be available.");

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<GameScene, TypeRef> context)
        => context.target.isLoaded && IsAvailable(context.argument)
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
    protected override EditorActionResult Execute(EditorActionContext<GameScene, TypeRef> context)
    {
        GameSystem created = queries.FindDeclaration(context.argument, SceneObjectKind.System) is { } declaration
                             ? edits.AddSerializedSystem(context.target, declaration)
                             : edits.AddSystem(context.target, context.argument.Resolve(types));
        return EditorActionResult.Success(EditorObjectReference.Capture(created));
    }

    private bool IsAvailable(TypeRef type)
        => type.IsValid(types) || queries.FindDeclaration(type, SceneObjectKind.System) is not null;
}
