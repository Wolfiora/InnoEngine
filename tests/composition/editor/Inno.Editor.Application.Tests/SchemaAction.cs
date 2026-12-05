using Inno.Editor.Interactions;

namespace Inno.Editor.Application.Tests;

[EditorAction("tests.schema")]
public sealed class SchemaAction : EditorArgumentAction<ActionSchemaArgument>
{
    protected override EditorActionResult Execute(EditorActionArgumentContext<ActionSchemaArgument> context)
        => EditorActionResult.Success();
}
