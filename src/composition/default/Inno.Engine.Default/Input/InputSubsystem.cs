using Inno.Input.Runtime;
using Inno.Runtime.Contracts;

namespace Inno.Engine.Default;

internal sealed class InputSubsystem
{
    internal RuntimeModuleRegistration Create(EngineSessionComposition context)
        => RuntimeModuleRegistration.For(owner => new InputRuntime(context.inputSource.CreateBackend(), owner.identities, owner.events));
}
