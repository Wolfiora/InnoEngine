using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.throwing-stop", order = 901)]
public sealed class ZThrowingStopModule : EditorModule
{
    protected override void OnStop(EditorContext context)
    {
        EditorRuntimeProbe probe = context.services.Get<EditorRuntimeProbe>();
        probe.throwingStops++;
        if (probe.failLateStop)
        {
            throw new InvalidOperationException("Injected module stop failure.");
        }
    }
}
