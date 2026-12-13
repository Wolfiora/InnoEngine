using Inno.Runtime.Contracts;
using Inno.Storage.Runtime;

namespace Inno.Engine.Default;

internal sealed class StorageSubsystem
{
    internal RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => RuntimeSubsystemBinding.For(_ => new StorageRuntime(context.createStorage()));
}
