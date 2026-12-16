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
        var options = new RuntimeSessionOptions
        {
            kind = RuntimeSessionKind.Preview,
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createBackends = _ => [new WorldInput()]
        };
        using RuntimeSession first = m_host.CreateSession(options);
        using RuntimeSession second = m_host.CreateSession(options);
        World a = first.modules.Get<World>();
        World b = second.modules.Get<World>();
        Assert.NotSame(a, b);
        Assert.Same(a.shared, b.shared);
        Assert.False(first.modules.TryGet(out Shared? _));
        Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([new InvalidDeclaration()]));
        Assert.Same(b.shared, m_host.hostModules.Get<Shared>());
        Assert.False(m_host.hostModules.TryGet(out World? _));
        Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([new MissingRequired()]));
        using (m_host.BindHostBackends([new Available()]))
        {
            Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([new Available()]));
            Assert.True(m_host.hostModules.TryGet(out AvailableModule? _));
            first.Dispose();
            Assert.True(b.shared.isStarted);
            Assert.True(b.isStarted);
        }
        Assert.False(m_host.hostModules.TryGet(out AvailableModule? _));
        Assert.Same(b.shared, m_host.hostModules.Get<Shared>());
        m_host.Dispose();
        Assert.True(b.stoppedWithProvider);
        Assert.False(b.shared.isStarted);
    }

    [Fact]
    public void StartupLookupOrdersPhasesAndRejectsMissingBackend()
    {
        var observers = new CollectibleObservers<Action>();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => (
            m_host.BindHostBackends([observers])
        ));
        Assert.Null(observers.snapshot);
        Assert.Contains(typeof(List<string>).FullName!, error.Message);
        List<string> events = [];
        using IDisposable devices = m_host.BindHostBackends([events, observers]);
        RuntimeModulePipeline pipeline = m_host.hostModules;
        Provider original = pipeline.Get<Provider>();
        Assert.DoesNotContain(pipeline.Describe(), static row => row.isModule);
        RuntimeModuleInfo backend = Assert.Single(pipeline.Describe(), static row => row.typeName == typeof(List<string>).FullName);
        Assert.Equal(typeof(List<string>).Assembly.GetName().Name, backend.source);
        Assert.NotNull(observers.snapshot);
        pipeline.BeginFrame(default);
        pipeline.Update(default);
        pipeline.EndFrame(default);
        devices.Dispose();
        Assert.Equal(["provider", "consumer", "consumer.stop", "provider.stop"], events);
        using IDisposable replacement = m_host.BindHostBackends([events, observers]);
        Assert.NotSame(original, m_host.hostModules.Get<Provider>());
        Assert.Single(observers.snapshot!.GetInvocationList());
    }

    [Fact]
    public void MissingRequiredDependencyRejectsBeforeStartup()
    {
        var missing = new MissingRequired();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([missing]));
        Assert.Contains("test.absent", error.Message);
        Assert.Equal(0, missing.startCount);
    }

    [Fact]
    public void DuplicateIdentityRejectsBothModulesBeforeStartup()
    {
        var first = new DuplicateFirst();
        var second = new DuplicateSecond();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
            m_host.BindHostBackends([first, second]));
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
        using IDisposable devices = m_host.BindHostBackends([consumer, available, unavailable]);
        RuntimeModulePipeline pipeline = m_host.hostModules;
        Assert.Equal(["test.available", "test.shared"], pipeline.descriptors.Select(item => item.id.value).Order());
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
        Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([required, optional]));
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
        using IDisposable devices = m_host.BindHostBackends([optional]);
        RuntimeModulePipeline pipeline = m_host.hostModules;
        Assert.Equal("test.shared", Assert.Single(pipeline.descriptors).id.value);
        Assert.Single(pipeline.startupDiagnostics);
        Assert.Equal(1, optional.releaseCount);
        devices.Dispose();
        Assert.Equal(1, optional.releaseCount);
    }

    [Fact]
    public void OptionalRetirementFailureFaultsInsteadOfDegrading()
    {
        var optional = new Optional();
        optional.failStart = true;
        optional.failRelease = true;
        Assert.Throws<AggregateException>(() => m_host.BindHostBackends([optional]));
        Assert.Equal(GenerationState.Faulted, m_host.generations.state);
        Assert.Equal(1, optional.releaseCount);
        Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([]));
        Assert.Throws<InvalidOperationException>(m_host.Dispose);
    }

    [Fact]
    public void OptionalMissingDependencyIsDiagnosedButCyclesStillReject()
    {
        var missing = new MissingOptional();
        using (m_host.BindHostBackends([missing]))
        {
            Assert.Single(m_host.hostModules.startupDiagnostics);
        }
        var a = new CycleA();
        var b = new CycleB();
        Assert.Throws<InvalidOperationException>(() => m_host.BindHostBackends([a, b]));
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
        Assert.Throws<RetirementTimeoutException>(() => host.BindHostBackends([timeout]));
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

    private sealed class InvalidDeclaration;

    [HostModule("test.invalid", backend = typeof(InvalidDeclaration))]
    private sealed class Mismatched : RuntimeModule;

    private sealed class WorldInput;

    [HostModule("test.shared")]
    private sealed class Shared : HostModule;

    [RuntimeModule("test.world", backend = typeof(WorldInput))]
    private sealed class World : RuntimeModule
    {
        internal Shared shared { get; private set; } = null!;
        internal bool stoppedWithProvider { get; private set; }

        protected override void OnStart(RuntimeContext context) => shared = context.hostModules.Get<Shared>();

        protected override void OnStop(RuntimeContext context) => stoppedWithProvider = shared.isStarted;
    }

    [HostModule("test.consumer", order = -100, backend = typeof(CollectibleObservers<Action>))]
    private sealed class Consumer : HostModule
    {
        protected override void OnStart(RuntimeContext context) => context.modules.Get<Provider>();

        protected override void OnUpdate(RuntimeContext context) => context.backends.Get<List<string>>().Add("consumer");

        protected override void OnStop(RuntimeContext context)
        {
            if (context.backends.TryGet(out List<string>? events)) events.Add("consumer.stop");
        }
    }

    [HostModule("test.provider", backend = typeof(CollectibleObservers<Action>))]
    private sealed class Provider : HostModule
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

    private sealed class MissingRequired : Probe;

    [HostModule(
        "test.required",
        backend = typeof(MissingRequired),
        dependencies = ["test.absent"]
    )]
    private sealed class MissingRequiredModule : ProbeModule<MissingRequired>;

    private sealed class DuplicateFirst : Probe;

    [HostModule("test.duplicate", backend = typeof(DuplicateFirst))]
    private sealed class DuplicateFirstModule : ProbeModule<DuplicateFirst>;

    private sealed class DuplicateSecond : Probe;

    [HostModule("test.duplicate", backend = typeof(DuplicateSecond))]
    private sealed class DuplicateSecondModule : ProbeModule<DuplicateSecond>;

    private sealed class MissingOptional : Probe;

    [HostModule(
        "test.optional",
        backend = typeof(MissingOptional),
        dependencies = ["test.absent"],
        requirement = RuntimeModuleRequirement.Optional
    )]
    private sealed class MissingOptionalModule : ProbeModule<MissingOptional>;

    private sealed class Optional : Probe;

    [HostModule(
        "test.optional",
        backend = typeof(Optional),
        requirement = RuntimeModuleRequirement.Optional
    )]
    private sealed class OptionalModule : ProbeModule<Optional>;

    private sealed class OptionalConsumer : Probe;

    [HostModule(
        "test.optional-consumer",
        backend = typeof(OptionalConsumer),
        dependencies = ["test.optional"],
        requirement = RuntimeModuleRequirement.Optional
    )]
    private sealed class OptionalConsumerModule : ProbeModule<OptionalConsumer>;

    private sealed class Available : Probe;

    [HostModule("test.available", backend = typeof(Available))]
    private sealed class AvailableModule : ProbeModule<Available>;

    private sealed class RequiredConsumer : Probe;

    [HostModule(
        "test.required",
        backend = typeof(RequiredConsumer),
        dependencies = ["test.optional"]
    )]
    private sealed class RequiredConsumerModule : ProbeModule<RequiredConsumer>;

    private sealed class CycleA : Probe;

    [HostModule(
        "test.a",
        backend = typeof(CycleA),
        dependencies = ["test.b"],
        requirement = RuntimeModuleRequirement.Optional
    )]
    private sealed class CycleAModule : ProbeModule<CycleA>;

    private sealed class CycleB : Probe;

    [HostModule(
        "test.b",
        backend = typeof(CycleB),
        dependencies = ["test.a"],
        requirement = RuntimeModuleRequirement.Optional
    )]
    private sealed class CycleBModule : ProbeModule<CycleB>;

    private sealed class TimeoutProbe : Probe;

    [HostModule("test.timeout", backend = typeof(TimeoutProbe))]
    private sealed class TimeoutProbeModule : ProbeModule<TimeoutProbe>;

    private abstract class Probe
    {
        internal int startCount;
        internal int releaseCount;
        internal bool failStart;
        internal bool failAttach;
        internal bool failRelease;
        internal Task? pending;
    }

    private abstract class ProbeModule<T> : HostModule
        where T : Probe
    {
        protected override void OnStart(RuntimeContext context)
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
