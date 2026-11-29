using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Editor.Hosting;
using Inno.Editor.Scene;

namespace Inno.Editor.Automation.Tests;

internal sealed class AutomationServerFixture : IAsyncDisposable
{
    private readonly CancellationTokenSource m_stopping = new();
    private readonly TaskCompletionSource<EditorAutomationSession> m_ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource m_finished = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal AutomationServerFixture(
        Func<EditorHost> open,
        string discovery,
        int cacheBytes = 16 * 1024 * 1024
    ) {
        var owner = new Thread(() => Run(open, discovery, cacheBytes)) { IsBackground = true, Name = "Editor automation fixture" };
        owner.Start();
    }

    public async ValueTask DisposeAsync()
    {
        m_stopping.Cancel();
        await m_finished.Task.WaitAsync(TimeSpan.FromSeconds(15));
        m_stopping.Dispose();
    }

    internal Task<EditorAutomationSession> ready => m_ready.Task;

    private void Run(
        Func<EditorHost> open,
        string discovery,
        int cacheBytes
    ) {
        try
        {
            RunHost(open, discovery, cacheBytes);
            m_finished.SetResult();
        }
        catch (Exception exception)
        {
            m_ready.TrySetException(exception);
            m_finished.TrySetException(exception);
        }
    }

    private void RunHost(
        Func<EditorHost> open,
        string discovery,
        int cacheBytes
    ) {
        using EditorHost host = open();
        if (!host.interactions.TryGetModule(out SceneQueries? scenes))
        {
            throw new InvalidOperationException("The authoring product did not supply scene queries.");
        }
        var server = new EditorAutomationServer(new EditorAutomationServerOptions
        {
            projectDirectory = host.project.projectDirectory,
            discoveryDirectory = discovery,
            responseCacheBytes = cacheBytes
        }, host.interactions, scenes!);
        try
        {
            m_ready.SetResult(server.session);
            while (!m_stopping.IsCancellationRequested)
            {
                server.Pump();
                host.Update(0);
                Thread.Sleep(1);
            }
        }
        finally
        {
            Stopwatch retirement = Stopwatch.StartNew();
            while (true)
            {
                try
                {
                    server.Dispose();
                    break;
                }
                catch (RetirementPendingException) when (retirement.Elapsed < TimeSpan.FromSeconds(5))
                {
                    Thread.Sleep(1);
                }
            }
        }
    }
}
