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

internal sealed class ModuleFixture(params object[] backends) : IRuntimeBackends
{
    public T Get<T>() where T : class => backends.OfType<T>().Single();

    public bool TryGet<T>([NotNullWhen(true)] out T? value) where T : class
    {
        value = backends.OfType<T>().SingleOrDefault();
        return value is not null;
    }

    internal static T Start<T>(params object[] inputs) where T : RuntimeModule, new()
    {
        var backend = new ModuleFixture(inputs);
        var resources = new LifetimeScope();
        if (!backend.TryGet(out TypeCatalog? types))
        {
            var host = resources.Own(new ModuleHost(new ModuleHostOptions
            {
                catalogSource = new DotNetAssemblyCatalogSource(typeof(T).Assembly)
            }));
            types = resources.Own(new TypeCatalog(host, new ReflectionTypeCatalogSource()));
        }
        var runtime = new T();
        runtime.Attach(new RuntimeContext(
            inputs.OfType<EventDispatcher>().SingleOrDefault() ?? new(), new(),
            inputs.OfType<IdentityAllocator>().SingleOrDefault() ?? new(), types, resources,
            RuntimeModuleLifetime.Session, backends: backend, content: inputs.OfType<IRuntimeContent>().SingleOrDefault()
        ));
        return runtime;
    }
}
