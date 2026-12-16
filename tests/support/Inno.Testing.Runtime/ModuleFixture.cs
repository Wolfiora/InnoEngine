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

public sealed class ModuleFixture(params object[] services) : IRuntimeServices
{
    public T Get<T>()
        where T : class => TryGet(out T? value) ? value : throw new InvalidOperationException($"Missing service '{typeof(T)}'.");

    public bool TryGet<T>([NotNullWhen(true)] out T? value)
        where T : class
    {
        value = services.OfType<T>().SingleOrDefault();
        return value is not null;
    }

    public static T Start<T>(params object[] inputs)
        where T : RuntimeModule, new() => Start<T>(CreateContext<T>(inputs));

    public static T Start<T>(RuntimeContext context)
        where T : RuntimeModule, new()
    {
        var runtime = new T();
        try
        {
            runtime.Attach(context);
            return runtime;
        }
        catch
        {
            runtime.Dispose();
            throw;
        }
    }

    public static RuntimeContext CreateContext<T>(params object[] inputs)
        where T : RuntimeModule
    {
        var resources = new LifetimeScope();
        var services = new ModuleFixture(inputs);
        if (!services.TryGet(out TypeCatalog? types))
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
            services: services,
            content: inputs.OfType<IRuntimeContent>().SingleOrDefault()
        );
    }
}
