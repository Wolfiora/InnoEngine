using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed class TestShortcutArguments(EditorActionProbe probe) : EditorShortcutArguments, IDisposable
{
    public override object? Capture(EditorShortcutContext context)
    {
        probe.captureCount++;
        return probe.argument;
    }

    public void Dispose() => probe.disposeCount++;
}
