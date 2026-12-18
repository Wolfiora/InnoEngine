using System;
using System.IO;
using System.Threading;
using Microsoft.Build.Framework;
using Inno.Core.IO;

namespace Inno.Build.Tasks;

// Queue writers separately so an up-to-date check can share an active Editor's product.
// MSBuild owns the leases even if a failed or canceled target never reaches AfterTargets.
internal sealed class DevelopmentBuildLease : IDisposable
{
    private readonly FileLease m_queue;
    private readonly string m_product;
    private FileLease? m_writer;

    private DevelopmentBuildLease(
        string product,
        FileLease queue
    ) {
        m_product = product;
        m_queue = queue;
    }

    /// <summary>
    /// Releases the deployment before admitting the next build, including after cancellation.
    /// Repeated disposal is safe.
    /// </summary>
    public void Dispose()
    {
        try
        {
            m_writer?.Dispose();
        }
        finally
        {
            m_queue.Dispose();
        }
    }

    internal FileLease Read(CancellationToken cancellationToken)
    {
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        return (File.Exists(m_product)
                ? FileLease.AcquireSharedAsync(m_product, timeout, cancellationToken)
                : FileLease.AcquireAsync(m_product, timeout, cancellationToken))
            .AsTask()
            .GetAwaiter()
            .GetResult();
    }

    internal void BeginWrite(CancellationToken cancellationToken)
        => m_writer = FileLease.AcquireAsync(m_product, TimeSpan.FromSeconds(10), cancellationToken).AsTask().GetAwaiter().GetResult();

    internal static DevelopmentBuildLease Begin(
        IBuildEngine4 engine,
        string product,
        CancellationToken cancellationToken
    ) {
        string queue = Path.ChangeExtension(product, ".build.lock");
        if (engine.GetRegisteredTaskObject(product, RegisteredTaskObjectLifetime.Build) is not null)
        {
            throw new InvalidOperationException("An Editor build already owns this output in the current build.");
        }
        FileLease? pending = null;
        try
        {
            engine.Yield();
            try
            {
                pending = FileLease.AcquireAsync(queue, Timeout.InfiniteTimeSpan, cancellationToken).AsTask().GetAwaiter().GetResult();
            }
            finally
            {
                engine.Reacquire();
            }
            cancellationToken.ThrowIfCancellationRequested();
            var lease = new DevelopmentBuildLease(product, pending);
            engine.RegisterTaskObject(product, lease, RegisteredTaskObjectLifetime.Build, allowEarlyCollection: false);
            pending = null;
            return lease;
        }
        finally
        {
            pending?.Dispose();
        }
    }

    internal static void RequireWriter(
        IBuildEngine4 engine,
        string product
    ) {
        object? owner = engine.GetRegisteredTaskObject(product, RegisteredTaskObjectLifetime.Build);
        if (owner is not DevelopmentBuildLease { m_writer: not null })
        {
            throw new InvalidOperationException("The Editor build no longer owns its output.");
        }
    }
}
