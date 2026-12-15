using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

[EditorAction(
    "authoring/invoke",
    description = "Invokes one versioned project command and applies its edits as a single history entry."
)]
internal sealed class InvokeAuthoringAction(
    SceneEdits edits,
    SceneQueries queries
) : SceneEditAction<AuthoringInvocation>(queries)
{
    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<EditorObjectReference, AuthoringInvocation> context)
        => context.targets.Count == 1
           ? Availability(edits.CheckAuthoringCommand(context.target, context.argument))
           : EditorActionAvailability.Unavailable("The command requires one authoring target.");

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<EditorObjectReference, AuthoringInvocation> context)
        => Complete(edits.InvokeAuthoringCommandAsync(context.target, context.argument, context.cancellationToken), [context.target]);
}
