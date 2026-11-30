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

public sealed class RuntimeSubsystemPolicyTests : IDisposable
{
    private readonly string m_root = Path.Combine(Path.GetTempPath(), "InnoSubsystemPolicyTests", Guid.NewGuid().ToString("N"));
    private readonly EngineHost m_host;

    public RuntimeSubsystemPolicyTests()
    {
        m_host = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeSubsystemPolicyTests).Assembly),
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

    [Fact]
    public void BindingFreezesDeclaredDependencies()
    {
        string[] dependencies = ["test.first"];
        Factory first = Create("test.first");
        RuntimeSubsystemBinding consumer = Create("test.ready", dependencies: dependencies).Bind();
        dependencies[0] = "test.changed";
        RuntimeSubsystemPipeline pipeline = m_host.CreateHostPipeline([consumer, first.Bind()]);
        Assert.Equal(["test.first", "test.ready"], pipeline.descriptors.Select(item => item.id.value));
        Assert.Empty(pipeline.startupDiagnostics);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OptionalUnavailabilityPropagatesToOptionalConsumers(bool missingDependency)
    {
        Factory unavailable = Create(
            "test.optional",
            RuntimeSubsystemRequirement.Optional,
            dependencies: missingDependency ? ["test.absent"] : []
        );
        unavailable.failCreate = !missingDependency;
        Factory consumer = Create(
            "test.consumer",
            RuntimeSubsystemRequirement.Optional,
            dependencies: ["test.optional"]
        );
        Factory available = Create("test.available");
        RuntimeSubsystemPipeline pipeline = m_host.CreateHostPipeline([consumer.Bind(), available.Bind(), unavailable.Bind()]);
        Assert.Equal("test.available", Assert.Single(pipeline.descriptors).id.value);
        Assert.Equal(2, pipeline.startupDiagnostics.Count);
        Assert.Equal(0, consumer.createCount);
        Assert.Equal(missingDependency ? 0 : 1, unavailable.releaseCount);
        m_host.generations.EnsureReady("start another owner");
    }

    [Fact]
    public void RequiredConsumerCannotRunWithoutFailedOptionalDependency()
    {
        Factory optional = Create("test.optional", RuntimeSubsystemRequirement.Optional);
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
        Factory optional = Create("test.optional", RuntimeSubsystemRequirement.Optional);
        optional.failCreate = !failAttach;
        optional.failAttach = failAttach;
        RuntimeSubsystemPipeline pipeline = m_host.CreateHostPipeline([optional.Bind()]);
        Assert.Empty(pipeline.descriptors);
        Assert.Single(pipeline.startupDiagnostics);
        Assert.Equal(1, optional.releaseCount);
        pipeline.Dispose();
        Assert.Equal(1, optional.releaseCount);
    }

    [Fact]
    public void OptionalRetirementFailureFaultsInsteadOfDegrading()
    {
        Factory optional = Create("test.optional", RuntimeSubsystemRequirement.Optional);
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
        Factory missing = Create("test.missing", RuntimeSubsystemRequirement.Optional, dependencies: ["test.absent"]);
        Assert.Single(m_host.CreateHostPipeline([missing.Bind()]).startupDiagnostics);
        Factory a = Create("test.a", RuntimeSubsystemRequirement.Optional, dependencies: ["test.b"]);
        Factory b = Create("test.b", RuntimeSubsystemRequirement.Optional, dependencies: ["test.a"]);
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
                new DotNetAssemblyCatalogSource(typeof(RuntimeSubsystemPolicyTests).Assembly),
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
        RuntimeSubsystemRequirement requirement = RuntimeSubsystemRequirement.Required,
        string[]? dependencies = null
    ) => new(new RuntimeSubsystemAttribute(id)
    {
        dependencies = dependencies ?? [],
        lifetime = RuntimeSubsystemLifetime.Host,
        requirement = requirement
    });

    private sealed class Factory(RuntimeSubsystemAttribute declaration)
    {
        internal int createCount;
        internal int releaseCount;
        internal bool failCreate;
        internal bool failAttach;
        internal bool failRelease;
        internal Task? pending;

        internal RuntimeSubsystemBinding Bind() => new(declaration, Create);

        private RuntimeSubsystem Create(RuntimeSubsystemContext context)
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
            return new Subsystem(this);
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

        private sealed class Subsystem(Factory factory) : RuntimeSubsystem
        {
            protected override void OnActivate()
            {
                if (factory.failAttach)
                {
                    throw new InvalidOperationException("attach failed");
                }
            }
        }
    }
}
