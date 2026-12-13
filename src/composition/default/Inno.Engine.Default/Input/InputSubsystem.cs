using Inno.Input.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal sealed class InputSubsystem
{
    internal RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => new RuntimeSubsystemBinding<InputRuntime>(
            owner => new InputRuntime(context.inputSource.CreateBackend(), owner.identities, owner.events)
        );
}
