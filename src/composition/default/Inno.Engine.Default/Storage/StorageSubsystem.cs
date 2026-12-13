using Inno.Runtime.Contracts;
using Inno.Storage.Runtime;

namespace Inno.Engine.Default;

internal sealed class StorageSubsystem
{
    internal RuntimeSubsystemBinding Create(EngineSessionComposition context)
        => new RuntimeSubsystemBinding<StorageRuntime>(_ => new StorageRuntime(context.createStorage()));
}
