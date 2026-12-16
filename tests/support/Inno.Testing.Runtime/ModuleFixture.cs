using System;
using System.ComponentModel.Design;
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
        where T : class => TryGet(out T? value) ? value : throw new InvalidOperationException($"Missing backend '{typeof(T)}'.");

    public bool TryGet<T>([NotNullWhen(true)] out T? value)
        where T : class
    {
        value = backends.OfType<T>().SingleOrDefault() ?? backends.OfType<ServiceContainer>().SingleOrDefault()?.GetService(typeof(T)) as T;
        return value is not null;
    }

    public static T Start<T, THost>(params object[] inputs)
        where T : RuntimeModule, new()
        where THost : HostModule, new()
    {
        var devices = new ServiceContainer();
        THost host = Start<THost>([..inputs, devices]);
        return Start<T>([..inputs, devices, host]);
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
        var resources = new LifetimeScope();
        if (!inputs.OfType<ServiceContainer>().Any())
        {
            inputs = [..inputs, resources.Own(new ServiceContainer())];
        }
        if (inputs.OfType<HostModule>().SingleOrDefault() is { } owner)
        {
            resources.Own(inputs.OfType<ServiceContainer>().Single());
            resources.Own(owner);
            inputs = inputs.Where(static item => item is not HostModule).ToArray();
        }
        var backend = new ModuleFixture(inputs);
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
        return new RuntimeContext(
            inputs.OfType<EventDispatcher>().SingleOrDefault() ?? resources.Own(new EventDispatcher()),
            new Inno.Core.Diagnostics.DiagnosticHub(),
            inputs.OfType<IdentityAllocator>().SingleOrDefault() ?? resources.Own(new IdentityAllocator()),
            types,
            resources,
            backends: backend,
            content: inputs.OfType<IRuntimeContent>().SingleOrDefault()
        );
    }
}
