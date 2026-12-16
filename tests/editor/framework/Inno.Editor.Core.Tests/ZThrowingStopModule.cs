using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.throwing-stop", order = 901)]
public sealed class ZThrowingStopModule : EditorModule
{
    public static bool throwOnStop;
    public static int stopCount;

    protected override void OnStop(EditorContext context)
    {
        stopCount++;
        if (throwOnStop)
        {
            throw new InvalidOperationException("Injected module stop failure.");
        }
    }
}
