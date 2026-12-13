using System;
using System.Collections.Generic;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

[EditorAction("tests/automation-large-artifact", description = "Produces an artifact at the single-artifact size limit.")]
internal sealed class AutomationLargeArtifactAction : EditorAction
{
    internal const int BYTE_COUNT = 16 * 1024 * 1024;

    protected override EditorActionResult Execute(EditorActionContext context)
    {
        var bytes = new byte[BYTE_COUNT];
        Array.Fill(bytes, (byte)0xFB);
        return new EditorActionResult(
            new Dictionary<string, string> { ["publication"] = "saved" },
            new EditorActionArtifact("image/png", bytes, takeOwnership: true)
        );
    }
}
