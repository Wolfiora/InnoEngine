using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.chain-b")]
public sealed class ChainDependencyModule : EditorModule
{
    protected override void OnStart(EditorContext context) => ShutdownOrder.events.Add("chain-b.start");

    protected override void OnStop(EditorContext context) => ShutdownOrder.events.Add("chain-b.stop");
}
