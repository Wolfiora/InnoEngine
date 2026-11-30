using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Core.Tests;

[EditorAction("tests.rebuild-during-action")]
public sealed class RebuildDuringAction(TypeCatalog types) : EditorAction
{
    protected override EditorActionResult Execute(EditorActionContext context)
    {
        types.Rebuild();
        return EditorActionResult.Success();
    }
}
