using System;
using System.Collections.Generic;
using System.Runtime.Loader;
using System.Threading;

namespace Inno.Core.Jobs;

/// <summary>
/// Controls compute policy and the active application entry for all participating Jobs clients.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Jobs.Tests.JobResourceManagerTests"/>
/// The default load context owns this policy. Isolated tools use <see cref="JobResourceClient"/>
/// to borrow capacity without creating a second owner or holding the application assembly alive.
/// </remarks>
public sealed class JobResourceManager : JobResourceClient
{
    private JobResourceManager()
        : base(ConnectOwner()) {}

    /// <summary>
    /// Gets the process owner shared by application hosts in the default load context.
    /// </summary>
    public static JobResourceManager instance { get; } = new();

    /// <summary>
    /// Updates admission across all domains. Existing operations finish with their original grants.
    /// </summary>
    /// <param name="capacity">
    /// The requested units, clamped between one and <see cref="JobResourceClient.maximumComputeCapacity"/>.
    /// </param>
    /// <param name="isPlaying">
    /// Reserves one unit for frame workers during Play whenever more than one unit is available.
    /// </param>
    public void ConfigureCompute(
        int capacity,
        bool isPlaying
    ) => compute.Configure(Math.Clamp(capacity, 1, maximumComputeCapacity), isPlaying);

    /// <summary>
    /// Binds the application entry's cancellation and child drain to all tool and role launches.
    /// </summary>
    /// <param name="cancellationToken">
    /// Requests shutdown of outstanding child processes and admission waits.
    /// </param>
    /// <returns>
    /// The unique entry lease. Disposal cancels outstanding work and waits for exit confirmation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Another entry owns this process.
    /// </exception>
    public IDisposable EnterEntry(CancellationToken cancellationToken = default)
    {
        lock (m_state)
        {
            if (m_state.ContainsKey(ENTRY_KEY))
            {
                throw new InvalidOperationException("The process already has a Jobs entry.");
            }

            var owner = new Entry(m_state, cancellationToken);
            m_state.Add(ENTRY_KEY, (owner.stop, owner.outstanding, owner.children));
            return owner;
        }
    }

    private static Dictionary<string, object> ConnectOwner()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(JobResourceManager).Assembly) != AssemblyLoadContext.Default)
        {
            throw new InvalidOperationException("Jobs policy requires the shared Core.Jobs assembly in the default load context.");
        }
        return JobAdmissionManager.Connect();
    }

    private sealed class Entry(
        Dictionary<string, object> state,
        CancellationToken cancellationToken
    ) : IDisposable
    {
        private bool m_stopping;
        private bool m_disposed;

        /// <inheritdoc/>
        public void Dispose()
        {
            lock (this)
            {
                if (m_disposed) return;
                if (!m_stopping)
                {
                    m_stopping = true;
                    try
                    {
                        stop.Cancel();
                    }
                    finally
                    {
                        lock (state)
                        {
                            outstanding.Signal();
                        }
                    }
                }
                if (!outstanding.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("Outstanding child processes did not exit during Jobs shutdown.");
                }

                lock (state)
                {
                    if (state.GetValueOrDefault(ENTRY_KEY) is not (CancellationTokenSource current, _, _)
                        || !ReferenceEquals(current, stop)
                    ) {
                        throw new InvalidOperationException("The Jobs entry registration is no longer current.");
                    }
                    state.Remove(ENTRY_KEY);
                }
                outstanding.Dispose();
                stop.Dispose();
                m_disposed = true;
            }
        }

        internal CancellationTokenSource stop { get; } = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        internal CountdownEvent outstanding { get; } = new(1);
        internal Dictionary<object, int> children { get; } = [];
    }
}
