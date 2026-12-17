using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.cycle-b")]
public sealed class CycleSecondModule : EditorModule
{
    protected override void OnStart(EditorContext context)
    {
        if (context.services.Get<EditorRuntimeProbe>().startCycle)
        {
            context.modules.Get<ChainDependentModule>();
        }
    }
}
