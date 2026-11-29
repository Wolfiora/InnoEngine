using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.interaction")]
public sealed class InteractionAction : EditorAction<InteractionTarget, string>
{
    protected override EditorActionAvailability Query(EditorActionContext<InteractionTarget, string> context)
        => string.IsNullOrWhiteSpace(context.argument)
           ? EditorActionAvailability.Unavailable("A name is required.")
           : EditorActionAvailability.available;

    protected override EditorActionResult Execute(EditorActionContext<InteractionTarget, string> context)
    {
        context.target.committedValue = context.argument;
        return EditorActionResult.Success();
    }
}
