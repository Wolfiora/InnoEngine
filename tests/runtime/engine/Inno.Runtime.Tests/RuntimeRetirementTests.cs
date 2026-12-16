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
    [InlineData(false)]
    [InlineData(true)]
    public void FailedStartupDrainsBeforeReleasingStartupResources(bool failAttach)
    {
        string root = Path.Combine(Path.GetTempPath(), "InnoStartupTests", Guid.NewGuid().ToString("N"));
        using EngineHost host = new EngineHostBuilder()
            .UseMetadataSources(
                new DotNetAssemblyCatalogSource(typeof(RuntimeRetirementTests).Assembly),
                new ReflectionTypeCatalogSource(),
                new ReflectionSerializationMetadataSource()
            )
            .Build();
        var resource = new Resource();
        var registration = new Resource();
        var failure = new StartupFailure(resource, registration, failAttach);
        try
        {
            Exception error = Assert.Throws<InvalidOperationException>(() => host.CreateSession(new RuntimeSessionOptions
            {
                applicationID = "startup.test",
                kind = RuntimeSessionKind.Play,
                createLogSink = _ => new FileLogSink(Path.Combine(Path.Combine(root, "startup.test"), "Logs")),
                jobExecutionMode = RuntimeJobExecutionMode.SingleThread,
                createServices = (
                    _,
                    resources
                ) =>
                {
                    resources.Own(registration);
                    return [RuntimeModuleFactory.For<SessionFailure>(), failure];
                }
            }));
            Assert.Equal("startup failure", error.Message);
            Assert.True(failure.observedRetainedResource);
            Assert.Equal(1, registration.disposeCount);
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
            createServices = (
                _,
                _
            ) => [RuntimeModuleFactory.For<StopPendingModule>(), new StopState(resource)]
        });
        StopPendingModule pending = session.modules.Get<StopPendingModule>();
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
                createServices = (
                    _,
                    _
                ) => [RuntimeModuleFactory.For<PendingModule>(), work, resource]
            });
            PendingModule pending = session.modules.Get<PendingModule>();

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
        StartupFailure failure = context.services.Get<StartupFailure>();
        context.resources.Own(failure.resource);
        LifetimeScope scope = failure.failAttach ? resources : context.resources;
        scope.Track(failure.DrainAsync(scope.cancellationToken));
        throw new InvalidOperationException("startup failure");
    }

    [RuntimeModule("tests.pending")]
    private sealed class PendingModule : RuntimeModule
    {
        internal bool stopped { get; private set; }

        protected override void OnStart(RuntimeContext context)
        {
            context.resources.Own(context.services.Get<Resource>());
            lifetime.Track(context.services.Get<TaskCompletionSource>().Task);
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
        Resource registration,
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

    [RuntimeModule("tests.failure.session")]
    private sealed class SessionFailure : RuntimeModule
    {
        protected override void OnStart(RuntimeContext context) => FailStartup(context, lifetime);

        protected override void OnStop(RuntimeContext context)
        {
            StartupFailure failure = context.services.Get<StartupFailure>();
            Assert.False(failure.resource.disposed);
            Assert.False(failure.registration.disposed);
        }
    }

    private sealed record StopState(Resource resource);

    [RuntimeModule("tests.stop")]
    private sealed class StopPendingModule : RuntimeModule
    {
        internal bool ready;
        internal int stopAttempts;

        protected override void OnStart(RuntimeContext context) => context.resources.Own(context.services.Get<StopState>().resource);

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
