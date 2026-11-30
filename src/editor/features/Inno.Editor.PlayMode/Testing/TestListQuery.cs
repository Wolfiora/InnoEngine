using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Interactions;

namespace Inno.Editor.PlayMode;

[EditorQuery(
    PlayModeInteractionIDs.C_TEST_LIST,
    description = "Lists project [EditorTest] and [PlayTest] methods with their kind, previewed scene and declaring assembly."
)]
internal sealed class TestListQuery(EditorTestModule tests) : EditorQuery<IReadOnlyList<EditorTestSnapshot>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<EditorTestSnapshot> Capture(EditorQueryContext context)
        => tests.Discover().Select(static test => test.snapshot).Skip(context.offset).Take(context.count).ToArray();
}
