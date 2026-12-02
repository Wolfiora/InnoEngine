using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-artifact", description = "Produces a neutral artifact for transport tests.")]
internal sealed class AutomationArtifactAction : EditorAction
{
    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.SuccessWithArtifact(
            new Dictionary<string, string> { ["publication"] = "saved" },
            new EditorActionArtifact("application/octet-stream", [1, 2, 3])
        );
}
