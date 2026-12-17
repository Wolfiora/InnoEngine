using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.chain-b")]
public sealed class ChainDependencyModule : EditorModule
{
    protected override void OnStart(EditorContext context) => context.services.Get<EditorRuntimeProbe>().events.Add("chain-b.start");

    protected override void OnStop(EditorContext context) => context.services.Get<EditorRuntimeProbe>().events.Add("chain-b.stop");
}
