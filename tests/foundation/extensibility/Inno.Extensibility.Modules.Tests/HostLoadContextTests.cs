using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Core.Execution;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;

namespace Inno.Extensibility.Modules.Tests;

public sealed class HostLoadContextTests
{
    [Fact]
    public void RetiringOneCatalogRevokesItsAccessAndReleasesItsObserverBeforeReopening()
    {
        Assembly root = typeof(ModuleHost).Assembly;
        using var first = new DotNetAssemblyCatalogSource(root);
        using var second = new DotNetAssemblyCatalogSource(root);
        WeakReference observer = Subscribe(first);

        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.GetAssemblies());
        Assert.Throws<ObjectDisposedException>(() => first.GetSharedAssemblies());
        Assert.Throws<ObjectDisposedException>(() => first.IsFrameworkReference("System"));
        Assert.Throws<ObjectDisposedException>(() => first.IsFrameworkAssembly(root));
        Assert.Throws<ObjectDisposedException>(() => first.changed += second.Dispose);
        Assert.Contains(root, second.GetSharedAssemblies());

        using var reopened = new DotNetAssemblyCatalogSource(root);
        second.Dispose();
        Assert.Contains(root, reopened.GetSharedAssemblies());
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(observer.IsAlive);
        GC.KeepAlive(first);
    }

    [Fact]
    public void IsolatedHostDiscoversItsOwnTypesAndReleasesItsContext()
    {
        string cache = Path.Combine(Path.GetTempPath(), "InnoIsolatedHostTests", Guid.NewGuid().ToString("N"));
        try
        {
            WeakReference context = DiscoverInIsolatedContext(cache);
            // Loader allocator finalization can require additional full collection cycles.
            for (int attempt = 0; attempt < 8 && context.IsAlive; attempt++)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            }
            Assert.False(context.IsAlive);
        }
        finally
        {
            if (Directory.Exists(cache))
            {
                Directory.Delete(cache, recursive: true);
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference Subscribe(DotNetAssemblyCatalogSource source)
    {
        List<int> observer = [];
        source.changed += observer.Clear;
        Assert.Throws<InvalidOperationException>(() => source.changed += observer.Clear);
        return new WeakReference(observer);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DiscoverInIsolatedContext(string cache)
    {
        var context = new IsolatedHostContext();
        var monitor = new WeakReference(context);
        try
        {
            Assembly modules = context.LoadFromAssemblyPath(typeof(ModuleHost).Assembly.Location);
            Assembly types = context.LoadFromAssemblyPath(typeof(TypeCatalog).Assembly.Location);
            Assembly adapter = context.LoadFromAssemblyPath(typeof(DotNetAssemblyCatalogSource).Assembly.Location);
            Type sourceType = adapter.GetType(typeof(DotNetAssemblyCatalogSource).FullName!, throwOnError: true)!;
            object source = Activator.CreateInstance(sourceType, [new[] { modules, types }])!;
            Type optionsType = modules.GetType(typeof(ModuleHostOptions).FullName!, throwOnError: true)!;
            object options = Activator.CreateInstance(optionsType)!;
            optionsType.GetProperty(nameof(ModuleHostOptions.catalogSource))!.SetValue(options, source);
            Type hostType = modules.GetType(typeof(ModuleHost).FullName!, throwOnError: true)!;
            using IDisposable host = (IDisposable)Activator.CreateInstance(hostType, options)!;
            Type catalogType = types.GetType(typeof(TypeCatalog).FullName!, throwOnError: true)!;
            Type metadataType = adapter.GetType(typeof(ReflectionTypeCatalogSource).FullName!, throwOnError: true)!;
            object metadata = Activator.CreateInstance(metadataType)!;
            using IDisposable catalog = (IDisposable)Activator.CreateInstance(catalogType, host, metadata)!;
            object snapshot = catalogType.GetProperty(nameof(TypeCatalog.current))!.GetValue(catalog)!;
            MethodInfo query = snapshot.GetType().GetMethod(nameof(TypeCacheSnapshot.TryGetTypeRef))!;
            Assert.True((bool)query.Invoke(snapshot, [hostType, null])!);
            Assert.False((bool)query.Invoke(snapshot, [typeof(ModuleHost), null])!);
        }
        finally
        {
            context.Unload();
        }
        return monitor;
    }

    private sealed class IsolatedHostContext() : AssemblyLoadContext("Inno isolated host", isCollectible: true)
    {
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            Assembly execution = typeof(LifetimeScope).Assembly;
            if (AssemblyName.ReferenceMatchesDefinition(assemblyName, execution.GetName()))
            {
                return execution;
            }
            if (!(assemblyName.Name ?? string.Empty).StartsWith("Inno.", StringComparison.Ordinal))
            {
                return null;
            }
            string path = Path.Combine(AppContext.BaseDirectory, assemblyName.Name + ".dll");
            return File.Exists(path) ? LoadFromAssemblyPath(path) : null;
        }
    }
}
