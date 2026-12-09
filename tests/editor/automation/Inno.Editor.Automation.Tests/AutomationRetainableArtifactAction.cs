using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-retainable-artifact", description = "Produces an artifact that fits one transport reply.")]
internal sealed class AutomationRetainableArtifactAction : EditorAction
{
    internal const int BYTE_COUNT = 512 * 1024;

    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.SuccessWithArtifact(
            new Dictionary<string, string> { ["publication"] = "saved" },
            new EditorActionArtifact("application/octet-stream", new byte[BYTE_COUNT])
        );
}
