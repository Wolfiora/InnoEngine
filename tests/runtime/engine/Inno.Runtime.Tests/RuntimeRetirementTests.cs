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
    public void FailedStartupDrainsBeforeReleasingStartupResources(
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
        var failure = new StartupFailure(resource, failAttach);
        try
        {
            Exception error = hostLifetime
                              ? Assert.Throws<InvalidOperationException>(() => host.BindHostBackends(
                                  [
                                      EngineModuleFactory.For<HostFailure>(),
                                      failure
                                  ]
                              ))
                              : Assert.Throws<InvalidOperationException>(() => host.CreateSession(new RuntimeSessionOptions
                              {
                                  applicationID = "startup.test",
                                  kind = RuntimeSessionKind.Play,
                                  createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(root, "startup.test"), "Logs")),
                                  jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                                  createBackends = _ => [EngineModuleFactory.For<SessionFailure>(), failure]
                              }));
            Assert.Equal("startup failure", error.Message);
            Assert.True(failure.observedRetainedResource);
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
        var resource = new Resource();
        RuntimeSession session = host.CreateSession(new RuntimeSessionOptions
        {
            applicationID = "stop.test",
            kind = RuntimeSessionKind.Play,
            createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(root, "stop.test"), "Logs")),
            jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
            createBackends = _ => [EngineModuleFactory.For<StopPendingSubsystem>(), new StopState(resource)]
        });
        StopPendingSubsystem pending = session.modules.Get<StopPendingSubsystem>();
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
        var work = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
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
                createBackends = _ => [EngineModuleFactory.For<PendingSubsystem>(), work, resource]
            });
            PendingSubsystem pending = session.modules.Get<PendingSubsystem>();

            Assert.Throws<RetirementPendingException>(session.Dispose);
            Assert.False(resource.disposed);
            Assert.False(pending.stopped);
            Assert.Throws<RetirementPendingException>(host.Dispose);
            Assert.False(resource.disposed);
            work.SetResult();
            host.Dispose();
            Assert.True(pending.stopped);
            Assert.True(resource.disposed);
            session.Dispose();
        }
        finally
        {
            work.TrySetResult();
            host.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static void FailStartup(
        RuntimeContext context,
        LifetimeScope resources
    ) {
        StartupFailure failure = context.backends.Get<StartupFailure>();
        context.resources.Own(failure.resource);
        LifetimeScope scope = failure.failAttach ? resources : context.resources;
        scope.Track(failure.DrainAsync(scope.cancellationToken));
        throw new InvalidOperationException("startup failure");
    }

    [RuntimeModule("tests.pending")]
    private sealed class PendingSubsystem : RuntimeModule
    {
        internal bool stopped { get; private set; }

        protected override void OnStart(RuntimeContext context)
        {
            context.resources.Own(context.backends.Get<Resource>());
            lifetime.Track(context.backends.Get<TaskCompletionSource>().Task);
        }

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

    private sealed record StartupFailure(
        Resource resource,
        bool failAttach
    ) {
        internal bool observedRetainedResource;

        internal async Task DrainAsync(CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            observedRetainedResource = !resource.disposed;
        }
    }

    [HostModule("tests.failure.host")]
    private sealed class HostFailure : HostModule
    {
        protected override void OnStart(RuntimeContext context) => FailStartup(context, lifetime);

        protected override void OnStop(RuntimeContext context) => Assert.False(context.backends.Get<StartupFailure>().resource.disposed);
    }

    [RuntimeModule("tests.failure.session")]
    private sealed class SessionFailure : RuntimeModule
    {
        protected override void OnStart(RuntimeContext context) => FailStartup(context, lifetime);

        protected override void OnStop(RuntimeContext context) => Assert.False(context.backends.Get<StartupFailure>().resource.disposed);
    }

    private sealed record StopState(Resource resource);

    [RuntimeModule("tests.stop")]
    private sealed class StopPendingSubsystem : RuntimeModule
    {
        internal bool ready;
        internal int stopAttempts;

        protected override void OnStart(RuntimeContext context) => context.resources.Own(context.backends.Get<StopState>().resource);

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
