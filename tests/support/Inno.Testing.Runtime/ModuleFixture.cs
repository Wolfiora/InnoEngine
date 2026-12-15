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

    public static T Start<T>(params object[] inputs)
        where T : RuntimeModule, new()
    {
        var runtime = new T();
        runtime.Attach(CreateContext<T>(inputs));
        return runtime;
    }

    public static RuntimeContext CreateContext<T>(params object[] inputs)
        where T : RuntimeModule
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
        return new RuntimeContext(
            inputs.OfType<EventDispatcher>().SingleOrDefault() ?? new EventDispatcher(),
            new Inno.Core.Diagnostics.DiagnosticHub(),
            inputs.OfType<IdentityAllocator>().SingleOrDefault() ?? new IdentityAllocator(),
            types,
            resources,
            RuntimeModuleLifetime.Session,
            backends: backend,
            content: inputs.OfType<IRuntimeContent>().SingleOrDefault()
        );
    }
}
