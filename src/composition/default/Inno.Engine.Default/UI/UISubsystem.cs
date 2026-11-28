using Inno.Runtime.Contracts;
using Inno.UI.Runtime;

namespace Inno.Engine.Default;

internal static class UISubsystem
{
    internal static RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => RuntimeSubsystemBinding.For(_ => new UIRuntime(
            context.adapters.ui.CreateBackend(context.selection.ui),
            context.artifacts
        ));
}
