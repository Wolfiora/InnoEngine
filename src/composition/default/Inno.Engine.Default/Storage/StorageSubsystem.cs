using Inno.Runtime.Contracts;
using Inno.Storage.Runtime;

namespace Inno.Engine.Default;

internal static class StorageSubsystem
{
    internal static RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => RuntimeSubsystemBinding.For(_ => new StorageRuntime(context.createStorage()));
}
