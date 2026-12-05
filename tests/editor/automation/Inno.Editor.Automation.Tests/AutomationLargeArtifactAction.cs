using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-large-artifact", description = "Produces an artifact at the single-artifact size limit.")]
internal sealed class AutomationLargeArtifactAction : EditorAction
{
    internal const int C_BYTE_COUNT = 16 * 1024 * 1024;

    protected override EditorActionResult Execute(EditorActionContext context)
    {
        var bytes = new byte[C_BYTE_COUNT];
        Array.Fill(bytes, (byte)0xFB);
        return EditorActionResult.SuccessWithArtifact(
            new Dictionary<string, string> { ["publication"] = "saved" },
            EditorActionArtifact.FromOwnedBytes("image/png", bytes)
        );
    }
}
