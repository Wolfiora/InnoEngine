using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.interaction")]
public sealed class InteractionAction : EditorAction<InteractionTarget, string>
{
    protected override EditorActionAvailability Query(EditorActionContext<InteractionTarget, string> context)
        => string.IsNullOrWhiteSpace(context.argument)
           ? new EditorActionAvailability("A name is required.")
           : new EditorActionAvailability();

    protected override EditorActionResult Execute(EditorActionContext<InteractionTarget, string> context)
    {
        context.target.committedValue = context.argument;
        return new EditorActionResult();
    }
}
