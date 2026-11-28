using System;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed class TestShortcutArguments : EditorShortcutArguments, IDisposable
{
    public static string? value;
    public static Action? capturing;
    public static int captureCount;
    public static int disposeCount;

    public override object? Capture(EditorShortcutContext context)
    {
        captureCount++;
        capturing?.Invoke();
        return value;
    }

    public void Dispose() => disposeCount++;
}
