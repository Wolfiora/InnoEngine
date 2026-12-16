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
    public void SessionsShareOneHostAcrossDeviceChangesAndRetireBeforeIt()
    {
        List<string> stopped = [];
        var shared = new Shared(stopped);
        m_host.ConfigureHostModules(shared);
        var options = new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Preview,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createBackends = _ => [EngineModuleFactory.For<World>(), stopped]
        };
        using RuntimeSession first = m_host.CreateSession(options);
        using RuntimeSession second = m_host.CreateSession(options);
        World a = first.modules.Get<World>();
        World b = second.modules.Get<World>();
        Assert.NotSame(a, b);
        Assert.Same(a, first.modules.Get<World>());
        Assert.Same(shared, m_host.hostModules.Get<Shared>());
        Assert.False(first.modules.TryGet(out Shared? _));
        Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([new Mismatched()]));
        Assert.Same(shared, m_host.hostModules.Get<Shared>());
        Assert.False(m_host.hostModules.TryGet(out World? _));
        Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([EngineModuleFactory.For<MissingRequiredModule>()]));
        using (m_host.BindHostBackends([new Display()]))
        {
            Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([new Display()]));
            Assert.True(m_host.hostModules.TryGet(out Display? _));
            first.Dispose();
            Assert.True(shared.isStarted);
            Assert.True(b.isStarted);
        }
        Assert.False(m_host.hostModules.TryGet(out Display? _));
        Assert.Same(shared, m_host.hostModules.Get<Shared>());
        m_host.Dispose();
        Assert.False(b.isStarted);
        Assert.Equal(["world", "world", "shared"], stopped);
        Assert.False(shared.isStarted);
    }

    [Fact]
    public void StartupLookupOrdersPhasesAndRejectsMissingBackend()
    {
        var observers = new CollectibleObservers<Action>();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => (
            StartSession([EngineModuleFactory.For<Consumer>(), EngineModuleFactory.For<Provider>(), observers])
        ));
        Assert.Null(observers.snapshot);
        Assert.Contains(typeof(List<string>).FullName!, error.Message);
        List<string> events = [];
        using RuntimeSession session = StartSession(
            [
                EngineModuleFactory.For<Consumer>(),
                EngineModuleFactory.For<Provider>(),
                events,
                observers
            ]
        );
        EngineModulePipeline pipeline = session.modules;
        Provider original = pipeline.Get<Provider>();
        EngineModuleDescriptor consumer = pipeline.descriptors.Single(static item => item.id.value == "test.consumer");
        Assert.Equal("test.provider", Assert.Single(consumer.dependencies).value);
        Assert.DoesNotContain(pipeline.Describe(), static row => row.isModule);
        RuntimeModuleInfo backend = Assert.Single(pipeline.Describe(), static row => row.typeName == typeof(List<string>).FullName);
        Assert.Equal(typeof(List<string>).Assembly.GetName().Name, backend.source);
        Assert.NotNull(observers.snapshot);
        pipeline.BeginFrame(default);
        pipeline.Update(default);
        pipeline.EndFrame(default);
        session.Dispose();
        Assert.Equal(["provider", "consumer", "consumer.stop", "provider.stop"], events);
        using RuntimeSession replacement = StartSession(
            [
                EngineModuleFactory.For<Consumer>(),
                EngineModuleFactory.For<Provider>(),
                events,
                observers
            ]
        );
        Assert.NotSame(original, replacement.modules.Get<Provider>());
        Assert.Single(observers.snapshot!.GetInvocationList());
    }

    [Fact]
    public void MissingRequiredDependencyRejectsBeforeStartup()
    {
        var missing = new MissingRequired();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => StartSession(
            [
                EngineModuleFactory.For<MissingRequiredModule>(),
                missing
            ]
        ));
        Assert.Contains("test.absent", error.Message);
        Assert.Equal(0, missing.startCount);
    }

    [Fact]
    public void DuplicateIdentityRejectsBothModulesBeforeStartup()
    {
        var first = new DuplicateFirst();
        var second = new DuplicateSecond();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            StartSession(
                [
                    EngineModuleFactory.For<DuplicateFirstModule>(),
                    EngineModuleFactory.For<DuplicateSecondModule>(),
                    first,
                    second
                ]
            ));
        Assert.Contains("test.duplicate", error.Message);
        Assert.Equal(0, first.startCount);
        Assert.Equal(0, second.startCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptionalUnavailabilityPropagatesToOptionalConsumers(bool missingDependency)
    {
        Probe unavailable = missingDependency ? new MissingOptional() : new Optional();
        unavailable.failStart = !missingDependency;
        var consumer = new OptionalConsumer();
        var available = new Available();
        using RuntimeSession session = StartSession(
            [
                EngineModuleFactory.For<OptionalConsumerModule>(),
                EngineModuleFactory.For<AvailableModule>(),
                missingDependency ? EngineModuleFactory.For<MissingOptionalModule>() : EngineModuleFactory.For<OptionalModule>(),
                consumer,
                available,
                unavailable
            ]
        );
        EngineModulePipeline pipeline = session.modules;
        Assert.Equal(["inno.runtime.scene", "test.available"], pipeline.descriptors.Select(item => item.id.value).Order());
        Assert.Equal(2, pipeline.startupDiagnostics.Count);
        Assert.Equal(0, consumer.startCount);
        Assert.Equal(missingDependency ? 0 : 1, unavailable.releaseCount);
        m_host.generations.EnsureReady("start another owner");
    }

    [Fact]
    public void RequiredConsumerCannotRunWithoutFailedOptionalDependency()
    {
        var optional = new Optional();
        optional.failStart = true;
        var required = new RequiredConsumer();
        Assert.Throws<InvalidOperationException>(() => StartSession(
            [
                EngineModuleFactory.For<RequiredConsumerModule>(),
                EngineModuleFactory.For<OptionalModule>(),
                required,
                optional
            ]
        ));
        Assert.Equal(0, required.startCount);
        Assert.Equal(1, optional.releaseCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptionalStartupIsUnavailableOnlyAfterResourcesRetire(bool failAttach)
    {
        var optional = new Optional();
        optional.failStart = !failAttach;
        optional.failAttach = failAttach;
        using RuntimeSession session = StartSession([EngineModuleFactory.For<OptionalModule>(), optional]);
        EngineModulePipeline pipeline = session.modules;
        Assert.Equal("inno.runtime.scene", Assert.Single(pipeline.descriptors).id.value);
        Assert.Single(pipeline.startupDiagnostics);
        Assert.Equal(1, optional.releaseCount);
        session.Dispose();
        Assert.Equal(1, optional.releaseCount);
    }

    [Fact]
    public void OptionalRetirementFailureFaultsInsteadOfDegrading()
    {
        var optional = new Optional();
        optional.failStart = true;
        optional.failRelease = true;
        Assert.Throws<AggregateException>(() => StartSession([EngineModuleFactory.For<OptionalModule>(), optional]));
        Assert.Equal(GenerationState.Faulted, m_host.generations.state);
        Assert.Equal(1, optional.releaseCount);
        Assert.Throws<InvalidOperationException>(() => StartSession([]));
        Assert.Throws<InvalidOperationException>(m_host.Dispose);
    }

    [Fact]
    public void OptionalMissingDependencyIsDiagnosedButCyclesStillReject()
    {
        var missing = new MissingOptional();
        using (RuntimeSession session = StartSession([EngineModuleFactory.For<MissingOptionalModule>(), missing]))
        {
            Assert.Single(session.modules.startupDiagnostics);
        }
        var a = new CycleA();
        var b = new CycleB();
        Assert.Throws<InvalidOperationException>(() => StartSession(
            [
                EngineModuleFactory.For<CycleAModule>(),
                EngineModuleFactory.For<CycleBModule>(),
                a,
                b
            ]
        ));
        Assert.Equal(0, a.startCount);
        Assert.Equal(0, b.startCount);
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
        var timeout = new TimeoutProbe();
        timeout.pending = pending.Task;
        timeout.failStart = true;
        Assert.Throws<RetirementTimeoutException>(() => host.BindHostBackends([new TimeoutProbeModule(), timeout]));
        Assert.Equal(0, timeout.releaseCount);
        Assert.Equal(GenerationState.Faulted, host.generations.state);
        Assert.Throws<InvalidOperationException>(() => host.BindHostBackends([]));
        pending.SetResult();
        Assert.Throws<RetirementTimeoutException>(host.Dispose);
        Assert.Throws<RetirementTimeoutException>(host.Dispose);
        Assert.Equal(0, timeout.releaseCount);
        Assert.Equal(GenerationState.Faulted, host.generations.state);
        Assert.Throws<RetirementTimeoutException>(host.modules.Dispose);
        host.logs.Dispose();
    }

    private RuntimeSession StartSession(IReadOnlyList<object> backends)
        => m_host.CreateSession(new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Preview,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createBackends = _ => backends
        });

    private static void StartProbe<T>(
        RuntimeContext context,
        LifetimeScope lifetime
    ) where T : Probe
    {
        T probe = context.backends.Get<T>();
        probe.startCount++;
        LifetimeScope scope = probe.failAttach ? lifetime : context.resources;
        scope.Own(new Resource(probe));
        if (probe.pending is not null)
        {
            scope.Track(probe.pending);
        }
        if (probe.failStart || probe.failAttach)
        {
            throw new InvalidOperationException("startup failed");
        }
    }

    private sealed class Mismatched : RuntimeModule;

    private sealed class Display : HostModule
    {
        protected override void OnStart(RuntimeContext context)
            => Assert.Throws<InvalidOperationException>(() => context.modules.Get<Shared>());
    }

    private sealed class Shared(List<string> stopped) : HostModule
    {
        protected override void OnStop(RuntimeContext context) => stopped.Add("shared");
    }

    [RuntimeModule("test.world")]
    private sealed class World : RuntimeModule
    {
        protected override void OnStart(RuntimeContext context) => Assert.False(context.modules.TryGet(out Shared? _));

        protected override void OnStop(RuntimeContext context) => context.backends.Get<List<string>>().Add("world");
    }

    [RuntimeModule("test.consumer", order = -100)]
    private sealed class Consumer : RuntimeModule
    {
        protected override void OnStart(RuntimeContext context) => context.modules.Get<Provider>();

        protected override void OnUpdate(RuntimeContext context) => context.backends.Get<List<string>>().Add("consumer");

        protected override void OnStop(RuntimeContext context)
        {
            if (context.backends.TryGet(out List<string>? events)) events.Add("consumer.stop");
        }
    }

    [RuntimeModule("test.provider")]
    private sealed class Provider : RuntimeModule
    {
        protected override void OnStart(RuntimeContext context)
        {
            context.backends.Get<CollectibleObservers<Action>>().Add(Observe);
            context.backends.Get<List<string>>();
        }

        protected override void OnUpdate(RuntimeContext context) => context.backends.Get<List<string>>().Add("provider");

        protected override void OnStop(RuntimeContext context)
        {
            context.backends.Get<CollectibleObservers<Action>>().Remove(Observe);
            if (context.backends.TryGet(out List<string>? events)) events.Add("provider.stop");
        }

        private static void Observe() {}
    }

    private sealed class MissingRequired : Probe;

    [RuntimeModule("test.required", dependencies = ["test.absent"])]
    private sealed class MissingRequiredModule : ProbeModule<MissingRequired>;

    private sealed class DuplicateFirst : Probe;

    [RuntimeModule("test.duplicate")]
    private sealed class DuplicateFirstModule : ProbeModule<DuplicateFirst>;

    private sealed class DuplicateSecond : Probe;

    [RuntimeModule("test.duplicate")]
    private sealed class DuplicateSecondModule : ProbeModule<DuplicateSecond>;

    private sealed class MissingOptional : Probe;

    [RuntimeModule("test.optional", dependencies = ["test.absent"], requirement = RuntimeModuleRequirement.Optional)]
    private sealed class MissingOptionalModule : ProbeModule<MissingOptional>;

    private sealed class Optional : Probe;

    [RuntimeModule("test.optional", requirement = RuntimeModuleRequirement.Optional)]
    private sealed class OptionalModule : ProbeModule<Optional>;

    private sealed class OptionalConsumer : Probe;

    [RuntimeModule(
        "test.optional-consumer",
        dependencies = ["test.optional"],
        requirement = RuntimeModuleRequirement.Optional
    )]
    private sealed class OptionalConsumerModule : ProbeModule<OptionalConsumer>;

    private sealed class Available : Probe;

    [RuntimeModule("test.available")]
    private sealed class AvailableModule : ProbeModule<Available>;

    private sealed class RequiredConsumer : Probe;

    [RuntimeModule("test.required", dependencies = ["test.optional"])]
    private sealed class RequiredConsumerModule : ProbeModule<RequiredConsumer>;

    private sealed class CycleA : Probe;

    [RuntimeModule("test.a", dependencies = ["test.b"], requirement = RuntimeModuleRequirement.Optional)]
    private sealed class CycleAModule : ProbeModule<CycleA>;

    private sealed class CycleB : Probe;

    [RuntimeModule("test.b", dependencies = ["test.a"], requirement = RuntimeModuleRequirement.Optional)]
    private sealed class CycleBModule : ProbeModule<CycleB>;

    private sealed class TimeoutProbe : Probe;

    private sealed class TimeoutProbeModule : HostModule
    {
        protected override void OnStart(RuntimeContext context) => StartProbe<TimeoutProbe>(context, lifetime);
    }

    private abstract class Probe
    {
        internal int startCount;
        internal int releaseCount;
        internal bool failStart;
        internal bool failAttach;
        internal bool failRelease;
        internal Task? pending;
    }

    private abstract class ProbeModule<T> : RuntimeModule
        where T : Probe
    {
        protected override void OnStart(RuntimeContext context) => StartProbe<T>(context, lifetime);
    }

    private sealed class Resource(Probe probe) : IDisposable
    {
        public void Dispose()
        {
            probe.releaseCount++;
            if (probe.failRelease)
            {
                throw new InvalidOperationException("resource retirement failed");
            }
        }
    }
}
