using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Execution;
using Inno.Extensibility.Reload;
using Inno.Runtime.Contracts;

namespace Inno.Runtime.Tests;

public sealed class RuntimeModulePolicyTests : IDisposable
{
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoModulePolicyTests", Guid.NewGuid().ToString("N"));
    private readonly EngineHost m_host;

    public RuntimeModulePolicyTests()
    {
        m_host = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeModulePolicyTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
    }

    public void Dispose()
    {
        m_host.Dispose();
        if (Directory.Exists(m_root))
        {
            Directory.Delete(m_root, recursive: true);
        }
    }

    [Fact]
    public void StartupLookupOrdersPhasesAndRejectsMissingBackend()
    {
        RuntimeModuleRegistration[] modules =
        [
            new RuntimeModuleRegistration(
                new RuntimeModuleAttribute("test.consumer") { lifetime = RuntimeModuleLifetime.Host, order = -100 },
                static _ => new Consumer()
            ) { implementation = typeof(Consumer) },
            new RuntimeModuleRegistration(
                new RuntimeModuleAttribute("test.provider") { lifetime = RuntimeModuleLifetime.Host },
                static _ => new Provider()
            ) { implementation = typeof(Provider) }
        ];
        var observers = new CollectibleObservers<Action>();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => (
            m_host.CreateHostPipeline(modules, [observers])
        ));
        Assert.Null(observers.snapshot);
        Assert.Contains(typeof(List<string>).FullName!, error.Message);
        List<string> events = [];
        using RuntimeModulePipeline pipeline = m_host.CreateHostPipeline(modules, [events, observers]);
        Provider original = pipeline.Get<Provider>();
        Assert.DoesNotContain(pipeline.Describe(), static row => row.isModule);
        RuntimeModuleInfo backend = Assert.Single(pipeline.Describe(), static row => row.typeName == typeof(List<string>).FullName);
        Assert.Equal(typeof(List<string>).Assembly.GetName().Name, backend.source);
        Assert.NotNull(observers.snapshot);
        pipeline.BeginFrame(default);
        pipeline.Update(default);
        pipeline.EndFrame(default);
        pipeline.Dispose();
        Assert.Equal(["provider", "consumer", "consumer.stop", "provider.stop"], events);
        using RuntimeModulePipeline replacement = m_host.CreateHostPipeline(modules, [events, observers]);
        Assert.NotSame(original, replacement.Get<Provider>());
        Assert.Single(observers.snapshot!.GetInvocationList());
    }

    [Fact]
    public void MissingRequiredDependencyRejectsBeforeConstruction()
    {
        Factory factory = Create("test.required", dependencies: ["test.absent"]);
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => m_host.CreateHostPipeline([factory.Bind()]));
        Assert.Contains("test.absent", error.Message);
        Assert.Equal(0, factory.createCount);
    }

    [Fact]
    public void DuplicateIdentityRejectsBothBindingsBeforeConstruction()
    {
        Factory first = Create("test.duplicate");
        Factory second = Create("test.duplicate");
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            m_host.CreateHostPipeline([first.Bind(), second.Bind()]));
        Assert.Contains("test.duplicate", error.Message);
        Assert.Equal(0, first.createCount);
        Assert.Equal(0, second.createCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptionalUnavailabilityPropagatesToOptionalConsumers(bool missingDependency)
    {
        Factory unavailable = Create(
            "test.optional",
            RuntimeModuleRequirement.Optional,
            dependencies: missingDependency ? ["test.absent"] : []
        );
        unavailable.failCreate = !missingDependency;
        Factory consumer = Create("test.consumer", RuntimeModuleRequirement.Optional, dependencies: ["test.optional"]);
        Factory available = Create("test.available");
        RuntimeModulePipeline pipeline = m_host.CreateHostPipeline([consumer.Bind(), available.Bind(), unavailable.Bind()]);
        Assert.Equal("test.available", Assert.Single(pipeline.descriptors).id.value);
        Assert.Equal(2, pipeline.startupDiagnostics.Count);
        Assert.Equal(0, consumer.createCount);
        Assert.Equal(missingDependency ? 0 : 1, unavailable.releaseCount);
        m_host.generations.EnsureReady("start another owner");
    }

    [Fact]
    public void RequiredConsumerCannotRunWithoutFailedOptionalDependency()
    {
        Factory optional = Create("test.optional", RuntimeModuleRequirement.Optional);
        optional.failCreate = true;
        Factory required = Create("test.required", dependencies: ["test.optional"]);
        Assert.Throws<InvalidOperationException>(() => m_host.CreateHostPipeline([required.Bind(), optional.Bind()]));
        Assert.Equal(0, required.createCount);
        Assert.Equal(1, optional.releaseCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptionalStartupIsUnavailableOnlyAfterFactoryResourcesRetire(bool failAttach)
    {
        Factory optional = Create("test.optional", RuntimeModuleRequirement.Optional);
        optional.failCreate = !failAttach;
        optional.failAttach = failAttach;
        RuntimeModulePipeline pipeline = m_host.CreateHostPipeline([optional.Bind()]);
        Assert.Empty(pipeline.descriptors);
        Assert.Single(pipeline.startupDiagnostics);
        Assert.Equal(1, optional.releaseCount);
        pipeline.Dispose();
        Assert.Equal(1, optional.releaseCount);
    }

    [Fact]
    public void OptionalRetirementFailureFaultsInsteadOfDegrading()
    {
        Factory optional = Create("test.optional", RuntimeModuleRequirement.Optional);
        optional.failCreate = true;
        optional.failRelease = true;
        Assert.Throws<AggregateException>(() => m_host.CreateHostPipeline([optional.Bind()]));
        Assert.Equal(GenerationState.Faulted, m_host.generations.state);
        Assert.Equal(1, optional.releaseCount);
        Assert.Throws<InvalidOperationException>(() => m_host.CreateHostPipeline([]));
        Assert.Throws<InvalidOperationException>(m_host.Dispose);
    }

    [Fact]
    public void OptionalMissingDependencyIsDiagnosedButCyclesStillReject()
    {
        Factory missing = Create("test.missing", RuntimeModuleRequirement.Optional, dependencies: ["test.absent"]);
        Assert.Single(m_host.CreateHostPipeline([missing.Bind()]).startupDiagnostics);
        Factory a = Create("test.a", RuntimeModuleRequirement.Optional, dependencies: ["test.b"]);
        Factory b = Create("test.b", RuntimeModuleRequirement.Optional, dependencies: ["test.a"]);
        Assert.Throws<InvalidOperationException>(() => m_host.CreateHostPipeline([a.Bind(), b.Bind()]));
        Assert.Equal(0, a.createCount);
        Assert.Equal(0, b.createCount);
    }

    [Fact]
    public void StartupTimeoutKeepsPendingHostPipelineAndPermanentlyFaultsAdmission()
    {
        string root = Path.Combine(m_root, "Timeout");
        EngineHost host = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeModulePolicyTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .UseRetirementTimeout(TimeSpan.FromTicks(1))
            .Build();
        var pending = new TaskCompletionSource();
        Factory factory = Create("test.timeout");
        factory.pending = pending.Task;
        factory.failCreate = true;
        Assert.Throws<RetirementTimeoutException>(() => host.CreateHostPipeline([factory.Bind()]));
        Assert.Equal(0, factory.releaseCount);
        Assert.Equal(GenerationState.Faulted, host.generations.state);
        Assert.Throws<InvalidOperationException>(() => host.CreateHostPipeline([]));
        pending.SetResult();
        Assert.Throws<RetirementTimeoutException>(host.Dispose);
        Assert.Throws<RetirementTimeoutException>(host.Dispose);
        Assert.Equal(0, factory.releaseCount);
        Assert.Equal(GenerationState.Faulted, host.generations.state);
        Assert.Throws<RetirementTimeoutException>(host.modules.Dispose);
        host.logs.Dispose();
    }

    private static Factory Create(
        string id,
        RuntimeModuleRequirement requirement = RuntimeModuleRequirement.Required,
        string[]? dependencies = null
    ) => new(new RuntimeModuleAttribute(id)
    {
        dependencies = dependencies ?? [],
        lifetime = RuntimeModuleLifetime.Host,
        requirement = requirement
    });

    private sealed class Consumer : RuntimeModule
    {
        protected override void OnStart(RuntimeContext context) => context.modules.Get<Provider>();

        protected override void OnUpdate(RuntimeContext context) => context.backends.Get<List<string>>().Add("consumer");

        protected override void OnStop(RuntimeContext context)
        {
            if (context.backends.TryGet(out List<string>? events)) events.Add("consumer.stop");
        }
    }

    private sealed class Provider : RuntimeModule
    {
        protected override void OnStart(RuntimeContext context)
        {
            context.backends.Get<CollectibleObservers<Action>>().Add(static () => {});
            context.backends.Get<List<string>>();
        }

        protected override void OnUpdate(RuntimeContext context) => context.backends.Get<List<string>>().Add("provider");

        protected override void OnStop(RuntimeContext context)
        {
            if (context.backends.TryGet(out List<string>? events)) events.Add("provider.stop");
        }
    }

    private sealed class Factory(RuntimeModuleAttribute declaration)
    {
        internal int createCount;
        internal int releaseCount;
        internal bool failCreate;
        internal bool failAttach;
        internal bool failRelease;
        internal Task? pending;

        internal RuntimeModuleRegistration Bind() => new(declaration, Create);

        private RuntimeModule Create(RuntimeContext context)
        {
            createCount++;
            context.resources.Own(new Resource(this));
            if (pending is not null)
            {
                context.resources.Track(pending);
            }
            if (failCreate)
            {
                throw new InvalidOperationException("factory failed");
            }
            return new Module(this);
        }

        private sealed class Resource(Factory factory) : IDisposable
        {
            public void Dispose()
            {
                factory.releaseCount++;
                if (factory.failRelease)
                {
                    throw new InvalidOperationException("resource retirement failed");
                }
            }
        }

        private sealed class Module(Factory factory) : RuntimeModule
        {
            protected override void OnStart(RuntimeContext context)
            {
                if (factory.failAttach)
                {
                    throw new InvalidOperationException("attach failed");
                }
            }
        }
    }
}
