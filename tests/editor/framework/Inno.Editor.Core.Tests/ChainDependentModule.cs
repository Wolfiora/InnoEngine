using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.chain-a")]
public sealed class ChainDependentModule : EditorModule
{
    protected override void OnStart(EditorContext context)
    {
        EditorRuntimeProbe probe = context.services.Get<EditorRuntimeProbe>();
        if (probe.startCycle)
        {
            context.modules.Get<CycleSecondModule>();
        }
        context.modules.Get<ChainDependencyModule>();
        probe.events.Add("chain-a.start");
    }

    protected override void OnStop(EditorContext context) => context.services.Get<EditorRuntimeProbe>().events.Add("chain-a.stop");
}
