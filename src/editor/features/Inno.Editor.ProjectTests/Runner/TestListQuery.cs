using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.ProjectTests;

[EditorQuery(
    "test/list",
    description = "Lists project [EditorTest] and [PlayTest] methods with their generation, kind, scene and assembly."
)]
internal sealed class TestListQuery(EditorTestModule tests) : EditorQuery<IReadOnlyList<EditorTestSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorTestSnapshot> Capture(EditorQueryContext context)
        => tests.Discover().Skip(context.offset).Take(context.count).ToArray();
}
