using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.chain-a")]
public sealed class ChainDependentModule : EditorModule
{
    public static bool startCycle;

    protected override void OnStart(EditorContext context)
    {
        if (startCycle)
        {
            context.modules.Get<CycleSecondModule>();
        }
        context.modules.Get<ChainDependencyModule>();
        ShutdownOrder.events.Add("chain-a.start");
    }

    protected override void OnStop(EditorContext context) => ShutdownOrder.events.Add("chain-a.stop");
}
