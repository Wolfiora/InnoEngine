using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Runtime;

namespace Inno.Editor.Automation.Tests;

internal sealed class AutomationServerFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource m_stopping = new();
    private readonly TaskCompletionSource<EditorAutomationSession> m_ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource m_finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TimeProvider m_artifactClock;

    internal AutomationServerFixture(
        string projectDirectory,
        string discovery,
        int cacheBytes = 16 * 1024 * 1024,
        TimeProvider? artifactClock = null
    ) {
        m_artifactClock = artifactClock ?? TimeProvider.System;
        var owner = new Thread(() => Run(projectDirectory, discovery, cacheBytes))
        {
            IsBackground = true,
            Name = "Editor automation fixture"
        };
        owner.Start();
    }

    public async ValueTask DisposeAsync()
    {
        m_stopping.Cancel();
        await m_finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
        m_stopping.Dispose();
    }

    internal AutomationClientRetirementProbe retirement { get; } = new();
    internal AutomationDeferredCompletion completion { get; } = new();
    internal Task<EditorAutomationSession> ready => m_ready.Task;

    internal static EditorInteractionRuntime CreateRuntime(
        LifetimeScope resources,
        string projectDirectory,
        AutomationClientRetirementProbe retirement,
        AutomationDeferredCompletion completion
    ) {
        LogRouter logs = resources.Own(new LogRouter());
        ModuleHost modules = resources.Own(
            new ModuleHost(new ModuleHostOptions
            {
                catalogSource = new StaticAssemblyCatalogSource(
                    [typeof(AutomationServerFixture).Assembly, typeof(EditorInteractionRuntime).Assembly],
                    []
                )
            })
        );
        TypeCatalog types = resources.Own(new TypeCatalog(modules, new AutomationTransportCatalogSource()));
        var identities = new IdentityAllocator();
        var probe = new AutomationTransportProbe();
        _ = identities.Register(probe);
        EditorInteractionRuntime runtime = resources.Own(
            new EditorInteractionRuntime(
                new EditorContext(projectDirectory, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
                types,
                logs,
                [identities, probe, retirement, completion],
                moduleIDs: ["tests.automation.client-retirement"]
            )
        );
        runtime.Start();
        return runtime;
    }

    internal static void Retire(Action release)
    {
        Stopwatch retirement = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                release();
                return;
            }
            catch (RetirementPendingException) when (retirement.Elapsed < TimeSpan.FromSeconds(5))
            {
                Thread.Sleep(1);
            }
        }
    }

    private void Run(
        string projectDirectory,
        string discovery,
        int cacheBytes
    ) {
        try
        {
            RunTransport(projectDirectory, discovery, cacheBytes);
            m_finished.SetResult();
        }
        catch (Exception exception)
        {
            m_ready.TrySetException(exception);
            m_finished.TrySetException(exception);
        }
    }

    private void RunTransport(
        string projectDirectory,
        string discovery,
        int cacheBytes
    ) {
        var resources = new LifetimeScope();
        try
        {
            EditorInteractionRuntime runtime = CreateRuntime(resources, projectDirectory, retirement, completion);
            EditorAutomationServer server = resources.Own(
                new EditorAutomationServer(
                    new EditorAutomationServerOptions
                    {
                        projectDirectory = projectDirectory,
                        discoveryDirectory = discovery,
                        responseCacheBytes = cacheBytes,
                        artifactClock = m_artifactClock
                    },
                    runtime.interactions
                )
            );
            m_ready.SetResult(server.session);
            while (!m_stopping.IsCancellationRequested)
            {
                _ = server.Pump();
                runtime.Update(default);
                runtime.Flush();
                Thread.Sleep(1);
            }
        }
        finally
        {
            Retire(resources.Dispose);
        }
    }
}
