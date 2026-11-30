using Inno.Input.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal static class InputSubsystem
{
    internal static RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => RuntimeSubsystemBinding.For(owner => new InputRuntime(context.inputSource.CreateBackend(), owner.identities, owner.events));
}
