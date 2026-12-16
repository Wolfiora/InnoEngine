using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Execution;

namespace Inno.Core.Diagnostics;

/// <summary>
/// Owns one host's complete diagnostic state and its presentation subscriptions.
/// </summary>
public sealed class DiagnosticHub : IDisposable
{
    private readonly Dictionary<string, DiagnosticReport> m_reports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> m_producerEpochs = new(StringComparer.Ordinal);
    private readonly List<IDiagnosticSink> m_sinks = [];
    private readonly object m_sync = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action<Exception>> m_sinkFailed = new();
    private long m_nextProducerEpoch;
    private volatile bool m_disposed;

    /// <summary>
    /// Occurs when a diagnostic presentation sink fails and is quarantined.
    /// </summary>
    /// <remarks>
    /// Observers execute synchronously during publication. Without an observer, or when an observer
    /// throws, the current implementation reports to standard error; a failure of that secondary
    /// writer can propagate. Unregistration or quarantine does not dispose the presentation sink.
    /// </remarks>
    public event Action<Exception>? sinkFailed
    {
        add
        {
            lock (m_sync)
            {
                ObjectDisposedException.ThrowIf(m_disposed, this);
                m_sinkFailed.Add(value);
            }
        }
        remove
        {
            lock (m_sync)
            {
                m_sinkFailed.Remove(value);
            }
        }
    }

    /// <summary>
    /// Activates a producer at an owner safe point, revoking any previous registration with the same ID.
    /// </summary>
    /// <param name="source">
    /// The stable owner-qualified producer identity.
    /// </param>
    /// <returns>
    /// A producer whose disposal clears only its own active registration.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The source is not initialized.
    /// </exception>
    public DiagnosticReporter CreateReporter(DiagnosticSource source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source.id);
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            long epoch = checked(++m_nextProducerEpoch);
            m_producerEpochs[source.id] = epoch;
            Clear(source);
            return new DiagnosticReporter(this, source, epoch);
        }
    }

    /// <summary>
    /// Binds this hub to the current asynchronous execution context.
    /// </summary>
    /// <returns>
    /// A strict last-in-first-out scope owned by the caller.
    /// </returns>
    /// <exception cref="ObjectDisposedException">
    /// The host has retired its diagnostics.
    /// </exception>
    public IDisposable EnterScope()
    {
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            return ExecutionBindingManager.instance.Enter<BindingKey, DiagnosticHub>(this);
        }
    }

    /// <summary>
    /// Registers a sink and synchronously replays every active report before registration completes.
    /// </summary>
    /// <param name="sink">
    /// The sink that receives current and future reports.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="sink"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The sink is already registered or cannot accept the current diagnostic snapshot.
    /// </exception>
    public void RegisterSink(IDiagnosticSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_sinks.Contains(sink))
            {
                throw new InvalidOperationException("The diagnostic sink is already registered.");
            }
            try
            {
                foreach (DiagnosticReport report in m_reports.Values)
                {
                    sink.Replace(report);
                }
            }
            catch (Exception exception)
            {
                throw new InvalidOperationException(
                    "The diagnostic sink rejected the active snapshot and was not registered.",
                    exception
                );
            }
            ObjectDisposedException.ThrowIf(m_disposed, this);
            m_sinks.Add(sink);
        }
    }

    /// <summary>
    /// Unregisters a sink so it receives no future diagnostic changes.
    /// </summary>
    /// <param name="sink">
    /// The sink to remove when registered.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="sink"/> is null.
    /// </exception>
    public void UnregisterSink(IDiagnosticSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (m_sync)
        {
            m_sinks.Remove(sink);
        }
    }

    /// <summary>
    /// Atomically replaces the complete diagnostic state published by one producer.
    /// </summary>
    /// <param name="source">
    /// The stable producer identity whose previous report is replaced.
    /// </param>
    /// <param name="diagnostics">
    /// The complete current report, or an empty collection to clear it.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when the source is invalid or the collection contains a null entry.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="diagnostics"/> is <see langword="null"/>.
    /// </exception>
    public void Set(
        DiagnosticSource source,
        IEnumerable<Diagnostic> diagnostics
    ) {
        ValidateSource(source);
        ArgumentNullException.ThrowIfNull(diagnostics);
        Diagnostic[] entries = diagnostics.ToArray();
        if (entries.Length == 0)
        {
            Clear(source);
            return;
        }
        if (entries.Any(static diagnostic => diagnostic is null))
        {
            throw new ArgumentException("A diagnostic collection cannot contain null entries.", nameof(diagnostics));
        }
        var report = new DiagnosticReport(source, Array.AsReadOnly(entries), DateTime.Now);
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            m_reports[source.id] = report;
            NotifySinks(static (
                sink,
                value
            ) => sink.Replace(value), report);
        }
    }

    /// <summary>
    /// Clears the active report published by one producer.
    /// </summary>
    /// <param name="source">
    /// The stable producer identity to clear.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="source"/> is invalid.
    /// </exception>
    public void Clear(DiagnosticSource source)
    {
        ValidateSource(source);
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (!m_reports.Remove(source.id, out DiagnosticReport? report))
            {
                return;
            }
            NotifySinks(static (
                sink,
                value
            ) => sink.Clear(value), report.source);
        }
    }

    /// <summary>
    /// Captures immutable current reports without registering a presentation sink.
    /// </summary>
    /// <returns>
    /// A source-ordered snapshot that remains readable after reports are replaced or cleared.
    /// </returns>
    /// <remarks>
    /// This method is thread-safe. Reports contain neutral values and do not retain producer instances.
    /// Capturing does not publish, clear or acknowledge diagnostics.
    /// </remarks>
    public IReadOnlyList<DiagnosticReport> Capture()
    {
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            return Array.AsReadOnly(m_reports.Values.OrderBy(static report => report.source.id, StringComparer.Ordinal).ToArray());
        }
    }

    /// <summary>
    /// Revokes all producer registrations and releases borrowed presentation subscriptions.
    /// </summary>
    public void Dispose()
    {
        lock (m_sync)
        {
            if (m_disposed) return;

            m_disposed = true;
            m_sinkFailed.Clear();
            m_sinks.Clear();
            m_producerEpochs.Clear();
            m_reports.Clear();
            callers.Clear();
        }
    }

    internal DiagnosticCallerResolver callers { get; } = new();

    internal static DiagnosticHub current
    {
        get
        {
            DiagnosticHub hub = ExecutionBindingManager.instance.Resolve<BindingKey, DiagnosticHub>();
            if (hub.m_disposed)
            {
                throw new ObjectDisposedException(nameof(DiagnosticHub));
            }
            return hub;
        }
    }

    internal object synchronizationRoot => m_sync;

    internal void SetForCaller(
        string group,
        Diagnostic diagnostic,
        Guid? targetID = null,
        string? displayName = null
    ) {
        ArgumentNullException.ThrowIfNull(diagnostic);
        Set(callers.Resolve(group, targetID, displayName), [diagnostic]);
    }

    internal void SetForCaller(
        string group,
        IEnumerable<Diagnostic> diagnostics,
        Guid? targetID = null,
        string? displayName = null
    ) {
        ArgumentNullException.ThrowIfNull(diagnostics);
        Set(callers.Resolve(group, targetID, displayName), diagnostics);
    }

    internal void SetOwned(
        DiagnosticSource source,
        long epoch,
        IReadOnlyList<Diagnostic> diagnostics
    ) {
        lock (m_sync)
        {
            if (!m_producerEpochs.TryGetValue(source.id, out long current) || current != epoch)
            {
                throw new ObjectDisposedException(nameof(DiagnosticReporter), "The diagnostic producer generation has retired.");
            }
            Set(source, diagnostics);
        }
    }

    internal void ReleaseOwned(
        DiagnosticSource source,
        long epoch
    ) {
        lock (m_sync)
        {
            if (!m_producerEpochs.TryGetValue(source.id, out long current) || current != epoch)
            {
                return;
            }
            m_producerEpochs.Remove(source.id);
            Clear(source);
        }
    }

    private void NotifySinks<TValue>(
        Action<IDiagnosticSink, TValue> callback,
        TValue value
    ) {
        IDiagnosticSink[] sinks = m_sinks.ToArray();
        for (int index = 0; index < sinks.Length; index++)
        {
            try
            {
                if (m_disposed) return;
                callback(sinks[index], value);
            }
            catch (Exception exception)
            {
                m_sinks.Remove(sinks[index]);
                Action<Exception>? observer = m_sinkFailed.snapshot;
                if (observer is null)
                {
                    Console.Error.WriteLine($"Diagnostic sink failed and was quarantined: {exception}");
                }
                else
                {
                    foreach (Action<Exception> handler in observer.GetInvocationList())
                    {
                        try
                        {
                            handler(exception);
                        }
                        catch (Exception observerFailure)
                        {
                            Console.Error.WriteLine($"Diagnostic failure observer failed: {observerFailure}");
                        }
                    }
                }
            }
        }
    }

    private static void ValidateSource(DiagnosticSource source)
    {
        if (string.IsNullOrWhiteSpace(source.id))
        {
            throw new ArgumentException("A valid diagnostic source is required.", nameof(source));
        }
    }

    private sealed class BindingKey;
}
