using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

[EditorAction(
    "authoring/invoke",
    description = "Invokes one versioned project command and applies its edits as a single history entry."
)]
internal sealed class InvokeAuthoringAction(
    SceneQueries scripting,
    IEditorInteractionHost interactions
) : EditorAction<EngineObject, AuthoringInvocation>
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EngineObject, AuthoringInvocation> context)
        => context.targets.Count == 1 && scripting.CanInvoke(context.argument)
           ? EditorActionAvailability.available
           : EditorActionAvailability.Unavailable("The command requires one target and an idle, current authoring generation.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EngineObject, AuthoringInvocation> context)
        => scripting.Invoke(
            interactions,
            EditorObjectReference.Capture(context.target),
            context.argument,
            context.cancellationToken
        );
}
