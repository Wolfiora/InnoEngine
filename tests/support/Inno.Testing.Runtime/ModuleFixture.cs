using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Inno.Adapter.Modules.DotNet;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Runtime.Contracts;

namespace Inno.Testing.Runtime;

public sealed class ModuleFixture(params object[] backends) : IRuntimeBackends
{
    public T Get<T>()
        where T : class => backends.OfType<T>().Single();

    public bool TryGet<T>([NotNullWhen(true)] out T? value)
        where T : class
    {
        value = backends.OfType<T>().SingleOrDefault();
        return value is not null;
    }

    public static T Start<T, THost>(params object[] inputs)
        where T : RuntimeModule, new()
        where THost : HostModule, new()
    {
        THost host = Start<THost>(inputs);
        return Start<T>([..inputs, new SharedModules(host)]);
    }

    public static T Start<T>(params object[] inputs)
        where T : EngineModule, new()
    {
        var runtime = new T();
        try
        {
            runtime.Attach(CreateContext<T>(inputs));
            return runtime;
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }

    public static RuntimeContext CreateContext<T>(params object[] inputs)
        where T : EngineModule
    {
        var backend = new ModuleFixture(inputs);
        var resources = new LifetimeScope();
        if (!backend.TryGet(out TypeCatalog? types))
        {
            ModuleHost host = resources.Own(
                new ModuleHost(new ModuleHostOptions
                {
                    catalogSource = new DotNetAssemblyCatalogSource(typeof(T).Assembly)
                })
            );
            types = resources.Own(new TypeCatalog(host, new ReflectionTypeCatalogSource()));
        }
        SharedModules? shared = inputs.OfType<SharedModules>().SingleOrDefault();
        if (shared is not null) resources.Own(shared);
        return new RuntimeContext(
            inputs.OfType<EventDispatcher>().SingleOrDefault() ?? resources.Own(new EventDispatcher()),
            new Inno.Core.Diagnostics.DiagnosticHub(),
            inputs.OfType<IdentityAllocator>().SingleOrDefault() ?? resources.Own(new IdentityAllocator()),
            types,
            resources,
            backends: backend,
            content: inputs.OfType<IRuntimeContent>().SingleOrDefault(),
            hostModules: shared
        );
    }

    private sealed class SharedModules(HostModule host) : IRuntimeModules, IDisposable
    {
        public T Get<T>()
            where T : class => (host as T) ?? throw new InvalidOperationException();

        public bool TryGet<T>([NotNullWhen(true)] out T? value)
            where T : class
        {
            value = host as T;
            return value is not null;
        }

        public void Dispose() => host.Dispose();
    }
}
