using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Core.Execution;
using Inno.Core.Logging;
using Inno.Runtime.Contracts;

namespace Inno.Runtime.Tests;

public sealed class RuntimeRetirementTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FailedStartupDrainsBeforeReleasingFactoryResources(
        bool hostLifetime,
        bool failAttach
    ) {
        string root = Path.Combine(Path.GetTempPath(), "InnoStartupTests", Guid.NewGuid().ToString("N"));
        using EngineHost host = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeRetirementTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
        var resource = new Resource();
        var factory = new FailingFactory(resource, hostLifetime, failAttach);
        try
        {
            Exception error = hostLifetime
                              ? Assert.Throws<InvalidOperationException>(() => host.CreateHostPipeline([factory.Bind()]))
                              : Assert.Throws<InvalidOperationException>(() => host.CreateSession(new RuntimeSessionOptions
                              {
                                  applicationID = "startup.test",
                                  kind = RuntimeSessionKind.Play,
                                  createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(root, "startup.test"), "Logs")),
                                  jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                                  createModules = _ => [factory.Bind()]
                              }));
            Assert.Equal("startup failure", error.Message);
            Assert.True(factory.observedRetainedResource);
            Assert.True(resource.disposed);
            Assert.Equal(1, resource.disposeCount);
            host.generations.EnsureReady("start after compensated startup");
            host.Dispose();
            Assert.Equal(1, resource.disposeCount);
        }
        finally
        {
            host.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void StopHookPendingRetainsDependenciesWithoutRepeatingCompletedOwners()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoStopTests", Guid.NewGuid().ToString("N"));
        using EngineHost host = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeRetirementTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
        var pending = new StopPendingSubsystem();
        var resource = new Resource();
        RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
        {
            applicationID = "stop.test",
            kind = RuntimeSessionKind.Play,
            createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(root, "stop.test"), "Logs")),
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createModules = _ => [new RuntimeModuleRegistration(new RuntimeModuleAttribute("tests.stop"), context =>
                {
                    context.resources.Own(resource);
                    return pending;
                })]
        });
        Assert.Throws<RetirementPendingException>(session.Dispose);
        Assert.False(resource.disposed);
        pending.ready = true;
        session.Dispose();
        Assert.True(resource.disposed);
        Assert.Equal(2, pending.stopAttempts);
        host.Dispose();
        Directory.Delete(root, recursive: true);
    }

    [Fact]
    public void PendingSessionRetainsDependenciesAndCanBeRetriedThroughHost()
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoRetirementTests", Guid.NewGuid().ToString("N"));
        var pending = new PendingSubsystem();
        var resource = new Resource();
        using EngineHost host = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeRetirementTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
        try
        {
            RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
            {
                applicationID = "retirement.test",
                kind = RuntimeSessionKind.Play,
                createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(root, "retirement.test"), "Logs")),
                jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                createModules = _ => [new RuntimeModuleRegistration(new RuntimeModuleAttribute("tests.pending"), context =>
                {
                    context.resources.Own(resource);
                    return pending;
                })]
            });

            Assert.Throws<RetirementPendingException>(session.Dispose);
            Assert.False(resource.disposed);
            Assert.False(pending.stopped);
            Assert.Throws<RetirementPendingException>(host.Dispose);
            Assert.False(resource.disposed);
            pending.work.SetResult();
            host.Dispose();
            Assert.True(pending.stopped);
            Assert.True(resource.disposed);
            session.Dispose();
        }
        finally
        {
            pending.work.TrySetResult();
            host.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private sealed class PendingSubsystem : RuntimeModule
    {
        internal TaskCompletionSource work { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal bool stopped { get; private set; }

        protected override void OnStart(RuntimeContext context) => lifetime.Track(work.Task);

        protected override void OnStop(RuntimeContext context) => stopped = true;
    }

    private sealed class Resource : IDisposable
    {
        public void Dispose()
        {
            disposed = true;
            disposeCount++;
        }

        internal bool disposed { get; private set; }
        internal int disposeCount { get; private set; }
    }

    private sealed class FailingFactory(
        Resource resource,
        bool hostLifetime,
        bool failAttach
    ) {
        internal bool observedRetainedResource;

        internal RuntimeModuleRegistration Bind()
            => new(
                new RuntimeModuleAttribute("tests.failure")
                {
                    lifetime = hostLifetime ? RuntimeModuleLifetime.Host : RuntimeModuleLifetime.Session
                },
                Create
            );

        internal async Task DrainAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            observedRetainedResource = !resource.disposed;
        }

        private RuntimeModule Create(RuntimeContext context)
        {
            context.resources.Own(resource);
            if (failAttach)
            {
                return new FailingSubsystem(this, resource);
            }
            context.resources.Track(DrainAsync(context.resources.cancellationToken));
            throw new InvalidOperationException("startup failure");
        }

        private sealed class FailingSubsystem(
            FailingFactory factory,
            Resource resource
        ) : RuntimeModule
        {
            protected override void OnStart(RuntimeContext context)
            {
                lifetime.Track(factory.DrainAsync(lifetime.cancellationToken));
                throw new InvalidOperationException("startup failure");
            }

            protected override void OnStop(RuntimeContext context) => Assert.False(resource.disposed);
        }
    }

    private sealed class StopPendingSubsystem : RuntimeModule
    {
        internal bool ready;
        internal int stopAttempts;

        protected override void OnStop(RuntimeContext context)
        {
            stopAttempts++;
            if (!ready)
            {
                throw new RetirementPendingException("native drain pending");
            }
        }
    }
}
