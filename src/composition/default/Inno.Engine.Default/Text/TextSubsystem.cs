using Inno.Runtime.Contracts;
using Inno.Text.Runtime;

namespace Inno.Engine.Default;

internal sealed class TextSubsystem
{
    internal RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => new RuntimeSubsystemBinding<TextRuntime>(_ => new TextRuntime(
            context.adapters.text.CreateBackend(context.selection.text),
            context.artifacts
        ));
}
