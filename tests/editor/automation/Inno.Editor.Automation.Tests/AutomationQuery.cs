using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorQuery("tests.automation-query", description = "Lists labeled probe entries for automation tests.")]
public sealed class AutomationQuery(IEditorQueries queries) : EditorQuery<string, IReadOnlyList<AutomationQueryEntry>>
{
    protected override IReadOnlyList<AutomationQueryEntry> Capture(EditorQueryContext<string> context)
    {
        List<AutomationQueryEntry> entries = [];
        int undo = queries.GetHistory().undoCount;
        for (int index = context.offset; index < context.offset + context.count && index < 3; index++)
        {
            entries.Add(new AutomationQueryEntry($"{context.argument}:{index}:{undo}", index));
        }
        return entries;
    }
}

public sealed record AutomationQueryEntry(
    string label,
    int index
);
