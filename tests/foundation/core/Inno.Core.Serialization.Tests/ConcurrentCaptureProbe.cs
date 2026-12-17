using System;
using System.Threading;

namespace Inno.Core.Serialization.Tests;

// Reflection creates the converter without arguments on a Parallel.For worker.
internal sealed class ConcurrentCaptureProbe : IDisposable
{
    private static readonly AsyncLocal<ConcurrentCaptureProbe?> CURRENT = new();

    private int m_constructions;
    private int m_disposals;

    internal ConcurrentCaptureProbe()
    {
        if (CURRENT.Value is not null)
        {
            throw new InvalidOperationException("A converter observation is already active on this flow.");
        }
        CURRENT.Value = this;
    }

    public void Dispose()
    {
        if (ReferenceEquals(CURRENT.Value, this))
        {
            CURRENT.Value = null;
        }
    }

    internal static ConcurrentCaptureProbe? current => CURRENT.Value;
    internal int constructions => Volatile.Read(ref m_constructions);
    internal int disposals => Volatile.Read(ref m_disposals);

    internal void RecordConstruction() => Interlocked.Increment(ref m_constructions);

    internal void RecordDisposal() => Interlocked.Increment(ref m_disposals);
}
