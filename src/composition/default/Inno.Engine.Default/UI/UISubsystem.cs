using Inno.Runtime.Contracts;
using Inno.UI.Runtime;

namespace Inno.Engine.Default;

internal sealed class UISubsystem
{
    internal RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => UIRuntime.CreateBinding(() => context.adapters.ui.CreateBackend(context.selection.ui), context.artifacts);
}
