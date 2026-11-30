using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-large-artifact", description = "Produces an artifact beyond the inline budget.")]
internal sealed class AutomationLargeArtifactAction : EditorAction
{
    internal const int C_BYTE_COUNT = 4 * 1024 * 1024;

    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.SuccessWithArtifact(
            new Dictionary<string, string> { ["publication"] = "saved" },
            new EditorActionArtifact("application/octet-stream", new byte[C_BYTE_COUNT])
        );
}
