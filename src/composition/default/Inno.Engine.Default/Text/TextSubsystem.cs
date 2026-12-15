using Inno.Runtime.Contracts;
using Inno.Text.Runtime;

namespace Inno.Engine.Default;

internal sealed class TextSubsystem
{
    internal RuntimeModuleRegistration Create(EngineSessionComposition context)
        => RuntimeModuleRegistration.For(_ => new TextRuntime(
            context.adapters.text.CreateBackend(context.selection.text),
            context.artifacts
        ));
}
