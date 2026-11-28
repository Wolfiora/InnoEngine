using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.interaction")]
public sealed class InteractionAction : EditorAction<InteractionTarget, string>
{
    protected override EditorActionState Query(EditorActionContext<InteractionTarget, string> context)
        => string.IsNullOrWhiteSpace(context.argument)
           ? new EditorActionState(true, false, unavailableReason: "A name is required.")
           : EditorActionState.enabled;

    protected override EditorActionResult Execute(EditorActionContext<InteractionTarget, string> context)
    {
        context.target.committedValue = context.argument;
        return EditorActionResult.Success();
    }
}
