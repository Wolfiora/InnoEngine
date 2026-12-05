using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-missing-artifact", description = "Produces artifact metadata without buffered bytes.")]
internal sealed class AutomationMissingArtifactPayloadAction : EditorAction
{
    internal const int C_BYTE_COUNT = 16 * 1024 * 1024 + 1;

    protected override EditorActionResult Execute(EditorActionContext context)
        => EditorActionResult.SuccessWithArtifact(
            new Dictionary<string, string> { ["publication"] = "saved" },
            new EditorActionArtifact("application/octet-stream", new byte[C_BYTE_COUNT])
        );
}
