using Inno.Runtime.Contracts;
using Inno.Storage.Runtime;

namespace Inno.Engine.Default;

internal sealed class StorageSubsystem
{
    internal RuntimeModuleRegistration Create(EngineSessionComposition context)
        => RuntimeModuleRegistration.For(_ => new StorageRuntime(context.createStorage()));
}
