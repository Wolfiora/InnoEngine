using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-staging-artifact", description = "Produces a multi-chunk artifact with a short trailing chunk.")]
internal sealed class AutomationStagingArtifactAction : EditorAction
{
    internal const int BYTE_COUNT = 5 * 512 * 1024 + 1;

    protected override EditorActionResult Execute(EditorActionContext context)
    {
        var bytes = new byte[BYTE_COUNT];
        Array.Fill(bytes, (byte)0xFB);
        return new EditorActionResult(
            new Dictionary<string, string> { ["publication"] = "saved" },
            new EditorActionArtifact("application/octet-stream", bytes, takeOwnership: true)
        );
    }
}
