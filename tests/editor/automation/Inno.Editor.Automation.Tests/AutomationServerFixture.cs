using System;
using System.Diagnostics;
using System.Linq;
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
        int cacheBytes = 16 * 1024 * 1024,
        bool hosted = false
    ) {
        var owner = new Thread(() => Run(open, discovery, cacheBytes, hosted)) { IsBackground = true, Name = "Editor automation fixture" };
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
        int cacheBytes,
        bool hosted
    ) {
        try
        {
            RunHost(open, discovery, cacheBytes, hosted);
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
        int cacheBytes,
        bool hosted
    ) {
        EditorHost host = open();
        EditorAutomationServer? server = null;
        try
        {
            if (!hosted)
            {
                if (!host.interactions.TryGetModule(out SceneQueries? scenes))
                {
                    throw new InvalidOperationException("The authoring product did not supply scene queries.");
                }
                server = new EditorAutomationServer(new EditorAutomationServerOptions
                {
                    projectDirectory = host.project.projectDirectory,
                    discoveryDirectory = discovery,
                    responseCacheBytes = cacheBytes
                }, host.interactions, scenes!);
            }
            m_ready.SetResult(server?.session ?? EditorAutomationSessions.Discover(discovery).Single());
            while (!m_stopping.IsCancellationRequested)
            {
                server?.Pump();
                host.Update(0);
                Thread.Sleep(1);
            }
        }
        finally
        {
            if (server is not null)
            {
                Retire(server.Dispose);
            }
            Retire(host.Dispose);
        }
    }

    private static void Retire(Action release)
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
}
