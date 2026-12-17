using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using Inno.Adapter.Modules.DotNet;
using Inno.Extensibility.Catalogs;
using Inno.Extensibility.Types;

namespace Inno.Assets.Pipeline.Tests;

internal sealed class AssetImportProbe : ITypeCatalogSource, IDisposable
{
    private readonly ReflectionTypeCatalogSource m_source = new();
    private int m_importCount;

    public void Dispose()
    {
        importStarted.Dispose();
        allowImport.Dispose();
    }

    public IReadOnlyList<Type> GetTypes(Assembly assembly) => m_source.GetTypes(assembly);

    public TypeCatalogMetadata GetMetadata(Type type) => m_source.GetMetadata(type);

    public Type? ConstructGenericType(
        Type definition,
        IReadOnlyList<Type> arguments
    ) => m_source.ConstructGenericType(definition, arguments);

    public bool CanCreateInstance(Type type) => m_source.CanCreateInstance(type);

    public object CreateInstance(Type type)
    {
        object instance = m_source.CreateInstance(type);
        switch (instance)
        {
            case ImporterConflictAssetImporterA first:
                first.duplicateExtension = duplicateExtension;
                break;
            case ImporterConflictAssetImporterB second:
                second.duplicateExtension = duplicateExtension;
                break;
            case DeferredAssetImporter deferred:
                deferred.isAvailable = deferredAvailable;
                break;
            case ExtensionDependentImporter extension:
                extension.tryResolve = TryResolve;
                break;
            case MutableAssetImporter mutable:
                mutable.onImport = () => mutableAttempts++;
                break;
            case SlowAssetImporter slow:
                slow.onImport = WaitForImport;
                break;
        }
        return instance;
    }

    internal bool duplicateExtension { get; set; }
    internal bool deferredAvailable { get; set; } = true;
    internal bool extensionAvailable { get; set; }
    internal int extensionAttempts { get; private set; }
    internal int mutableAttempts { get; private set; }
    internal int importCount => Volatile.Read(ref m_importCount);
    internal ManualResetEventSlim importStarted { get; } = new(false);
    internal ManualResetEventSlim allowImport { get; } = new(false);

    private bool TryResolve()
    {
        extensionAttempts++;
        return extensionAvailable;
    }

    private void WaitForImport()
    {
        Interlocked.Increment(ref m_importCount);
        importStarted.Set();
        if (!allowImport.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException("The slow importer test gate was not released.");
        }
    }
}
