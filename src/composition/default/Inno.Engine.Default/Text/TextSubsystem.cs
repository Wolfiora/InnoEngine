using Inno.Runtime.Contracts;
using Inno.Text.Runtime;

namespace Inno.Engine.Default;

internal static class TextSubsystem
{
    internal static RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => RuntimeSubsystemBinding.For(_ => new TextRuntime(
            context.adapters.text.CreateBackend(context.selection.text),
            context.artifacts
        ));
}
