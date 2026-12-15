using Inno.Runtime.Contracts;
using Inno.UI.Runtime;

namespace Inno.Engine.Default;

internal sealed class UISubsystem
{
    internal RuntimeModuleRegistration Create(EngineSessionComposition context)
        => RuntimeModuleRegistration.For(_ => new UIRuntime(
            context.adapters.ui.CreateBackend(context.selection.ui),
            context.artifacts
        ));
}
