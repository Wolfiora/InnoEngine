using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-staging-artifact", description = "Produces a multi-chunk artifact with a short trailing chunk.")]
internal sealed class AutomationStagingArtifactAction : EditorAction
{
    internal const int C_BYTE_COUNT = 5 * 512 * 1024 + 1;

    protected override EditorActionResult Execute(EditorActionContext context)
    {
        var bytes = new byte[C_BYTE_COUNT];
        Array.Fill(bytes, (byte)0xFB);
        return EditorActionResult.SuccessWithArtifact(
            new Dictionary<string, string> { ["publication"] = "saved" },
            EditorActionArtifact.FromOwnedBytes("application/octet-stream", bytes)
        );
    }
}
