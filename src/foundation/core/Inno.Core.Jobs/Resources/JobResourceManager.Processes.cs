using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Core.Jobs;

public sealed partial class JobResourceManager
{
    private const int MAX_STREAM_BYTES = 16 * 1024 * 1024;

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

    /// <summary>
    /// Samples the entry and its directly owned children, including workers still retiring.
    /// Transferred independent entries stop contributing at handoff. Operating system counters
    /// include runtime and driver threads and may omit a process that exits during sampling.
    /// </summary>
    /// <returns>
    /// A point-in-time sample with a separate count of processes whose counters were unavailable.
    /// </returns>
    public JobProcessStatistics GetProcessStatistics()
    {
        int[] ids;
        lock (m_state)
        {
            Dictionary<object, int>? children = GetEntry()?.children;
            ids = new int[1 + (children?.Count ?? 0)];
            ids[0] = Environment.ProcessId;
            children?.Values.CopyTo(ids, 1);
        }

        int unavailable = 0;
        int threads = 0;
        long residentBytes = 0;
        TimeSpan cpu = TimeSpan.Zero;
        foreach (int id in ids)
        {
            try
            {
                using Process process = Process.GetProcessById(id);
                TimeSpan time = process.TotalProcessorTime;
                long resident = process.WorkingSet64;
                threads += process.Threads.Count;
                residentBytes += resident;
                cpu += time;
            }
            catch (Exception exception) when (
                exception is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException
            )
            {
                unavailable++;
            }
        }
        return new JobProcessStatistics(
            ids.Length,
            unavailable,
            threads,
            residentBytes,
            cpu,
            MAX_PENDING - m_pending.CurrentCount
        );
    }

    /// <summary>
    /// Starts a new application under provisional ownership until its first frame is acknowledged.
    /// </summary>
    /// <param name="start">
    /// The independent application's launch configuration.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels launch or stops the child before handoff.
    /// </param>
    /// <returns>
    /// A lease eligible for transfer to an independent entry.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Parent capacity is unavailable or the child could not start.
    /// </exception>
    public OwnedProcess StartEntry(
        ProcessStartInfo start,
        CancellationToken cancellationToken = default
    ) => LaunchAsync(start, 1, 1, independent: true, wait: false, null, null, cancellationToken).GetAwaiter().GetResult();

    /// <summary>
    /// Starts a protocol worker immediately. The caller owns both protocol streams through exit.
    /// </summary>
    /// <param name="start">
    /// The worker launch settings. Jobs writes the granted quota into the child environment.
    /// </param>
    /// <param name="quota">
    /// The positive number of child capacity units required together.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels launch or terminates the running worker tree.
    /// </param>
    /// <returns>
    /// A lease to dispose after protocol shutdown.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The requested capacity is unavailable or launch failed.
    /// </exception>
    public OwnedProcess StartProcess(
        ProcessStartInfo start,
        int quota = 1,
        CancellationToken cancellationToken = default
    ) => LaunchAsync(start, quota, quota, independent: false, wait: false, null, null, cancellationToken).GetAwaiter().GetResult();

    /// <summary>
    /// Starts a child without waiting and registers its grant in an owner-defined lifetime group.
    /// </summary>
    /// <param name="start">
    /// The exclusive launch settings, including the caller's stream configuration.
    /// </param>
    /// <param name="group">
    /// The reference identity used by operations that must retain this child.
    /// </param>
    /// <param name="quota">
    /// The positive number of child capacity units required together.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels launch or stops the running tree.
    /// </param>
    /// <returns>
    /// The child lease after successful admission and launch.
    /// </returns>
    public OwnedProcess StartProcess(
        ProcessStartInfo start,
        object group,
        int quota = 1,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(group);
        return LaunchAsync(start, quota, quota, independent: false, wait: false, null, group, cancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>
    /// Waits for sufficient capacity and starts a child whose streams are managed by the caller.
    /// </summary>
    /// <param name="start">
    /// The exclusive launch settings, including the caller's stream configuration.
    /// </param>
    /// <param name="quota">
    /// The positive number of child capacity units required together.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels queue admission or stops the running tree.
    /// </param>
    /// <returns>
    /// The child lease after successful admission and launch.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The admission queue is full or launch failed.
    /// </exception>
    public Task<OwnedProcess> StartProcessAsync(
        ProcessStartInfo start,
        int quota = 1,
        CancellationToken cancellationToken = default
    ) => LaunchAsync(start, quota, quota, independent: false, wait: true, null, null, cancellationToken);

    /// <summary>
    /// Starts a tool with one or more whole capacity units, without waiting for optional parallelism.
    /// </summary>
    /// <param name="start">
    /// The exclusive tool settings. Jobs supplies the granted concurrency to the child.
    /// </param>
    /// <param name="allowParallelism">
    /// Allows up to four units when available; otherwise the tool receives one unit.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels a queued launch or terminates a running tree.
    /// </param>
    /// <returns>
    /// The child lease after admission and launch.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The queue is full, launch fails, or the minimum cannot fit alongside a retained child.
    /// </exception>
    public Task<OwnedProcess> StartToolProcessAsync(
        ProcessStartInfo start,
        bool allowParallelism,
        CancellationToken cancellationToken = default
    ) => LaunchAsync(
        start,
        1,
        allowParallelism ? Math.Min(4, processCapacity) : 1,
        independent: false,
        wait: true,
        null,
        null,
        cancellationToken
    );

    /// <summary>
    /// Keeps admission from depending on the exit of children in an owner-defined lifetime group.
    /// </summary>
    /// <param name="group">
    /// The same reference identity used to start the group's children.
    /// </param>
    /// <returns>
    /// A scope to dispose in the same logical flow, in reverse acquisition order.
    /// </returns>
    /// <remarks>
    /// Admission rejects requests that cannot progress beside the group's live grants, including through Jobs IO.
    /// </remarks>
    public IDisposable RetainProcessGroupForAdmission(object group)
    {
        ArgumentNullException.ThrowIfNull(group);
        return m_processes.Retain(group);
    }

    /// <summary>
    /// Runs a noninteractive tool, draining both output pipes concurrently.
    /// </summary>
    /// <param name="start">
    /// The exclusive tool settings. Jobs enables redirection and supplies the quota.
    /// </param>
    /// <param name="quota">
    /// The positive number of capacity units to reserve.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels a queued launch or terminates a running tree.
    /// </param>
    /// <returns>
    /// The confirmed exit code and both streams, including nonzero tool exits.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Cancellation stopped admission or execution.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A captured stream exceeded 16 MiB of decoded text.
    /// </exception>
    public Task<ProcessOutput> RunProcessAsync(
        ProcessStartInfo start,
        int quota = 1,
        CancellationToken cancellationToken = default
    ) => RunProcessAsync(start, null, quota, cancellationToken);

    /// <summary>
    /// Runs a tool using an optional platform launcher for specialized executable and pipe creation.
    /// </summary>
    /// <param name="start">
    /// The exclusive tool settings. Jobs enables redirection and supplies the quota.
    /// </param>
    /// <param name="launcher">
    /// The platform creation boundary, or null for ordinary managed launch.
    /// </param>
    /// <param name="quota">
    /// The positive number of capacity units to reserve.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels a queued launch or terminates the running tree.
    /// </param>
    /// <returns>
    /// The exit code and captured streams after all pumps retire.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A noninteractive tool requests a standard input pipe.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A captured stream exceeded 16 MiB of decoded text.
    /// </exception>
    public async Task<ProcessOutput> RunProcessAsync(
        ProcessStartInfo start,
        Func<ProcessStartInfo, (Process process, StreamReader output, StreamReader error)>? launcher,
        int quota = 1,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(start);
        cancellationToken.ThrowIfCancellationRequested();
        if (start.RedirectStandardInput)
        {
            throw new ArgumentException("Use a protocol lease for redirected input.", nameof(start));
        }

        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        StreamReader? output = null;
        StreamReader? error = null;
        await using OwnedProcess child = await LaunchAsync(
            start,
            quota,
            quota,
            independent: false,
            wait: true,
            launcher is null ? null : StartPlatform,
            null,
            cancellationToken
        ).ConfigureAwait(false);
        using StreamReader standardOutput = output ?? child.process.StandardOutput;
        using StreamReader standardError = error ?? child.process.StandardError;
        Task<string> readOutput = CaptureAsync(standardOutput);
        Task<string> readError = CaptureAsync(standardError);
        int code = await child.DrainAsync([readOutput, readError], cancellationToken).ConfigureAwait(false);
        return new ProcessOutput(code, await readOutput.ConfigureAwait(false), await readError.ConfigureAwait(false));

        Process StartPlatform(ProcessStartInfo settings)
        {
            (Process process, output, error) = launcher!(settings);
            return process;
        }
    }

    private async Task<string> CaptureAsync(StreamReader stream)
    {
        var result = new StringBuilder();
        var buffer = new char[4096];
        int count;
        while ((count = await stream.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            if (result.Length + count > MAX_STREAM_BYTES / sizeof(char))
            {
                throw new InvalidDataException($"Tool output exceeded the {MAX_STREAM_BYTES} byte capture limit.");
            }
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }

    private async Task<OwnedProcess> LaunchAsync(
        ProcessStartInfo start,
        int quota,
        int maximumQuota,
        bool independent,
        bool wait,
        Func<ProcessStartInfo, Process>? launcher,
        object? group,
        CancellationToken cancellationToken
    ) {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quota);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(quota, processCapacity);
        cancellationToken.ThrowIfCancellationRequested();
        if (start.UseShellExecute)
        {
            throw new ArgumentException("Owned processes require direct execution.", nameof(start));
        }
        if (!m_pending.Wait(0))
        {
            throw new InvalidOperationException("The process admission queue is full.");
        }

        ProcessClaim? claim = null;
        try
        {
            lock (m_state)
            {
                (CancellationTokenSource stop, CountdownEvent outstanding, Dictionary<object, int> children)? entry = GetEntry();
                entry?.stop.Token.ThrowIfCancellationRequested();
                claim = new ProcessClaim(m_processes, m_state, entry, cancellationToken);
            }

            await claim.ReserveAsync(start.FileName, quota, maximumQuota, wait, group).ConfigureAwait(false);
            if (!independent)
            {
                string grant = claim.quota.ToString(CultureInfo.InvariantCulture);
                start.Environment[QUOTA_VARIABLE] = grant;
                start.Environment["DOTNET_PROCESSOR_COUNT"] = grant;
                start.Environment["CMAKE_BUILD_PARALLEL_LEVEL"] = grant;
            }
            claim.cancellationToken.ThrowIfCancellationRequested();
            Process process = launcher is null
                              ? Process.Start(start) ?? throw new InvalidOperationException($"Cannot start '{start.FileName}'.")
                              : launcher(start);
            claim.Attach(process.Id);
            var child = new OwnedProcess(process, claim, independent);
            claim = null;
            return child;
        }
        finally
        {
            claim?.Dispose();
            m_pending.Release();
        }
    }

    private (CancellationTokenSource stop, CountdownEvent outstanding, Dictionary<object, int> children)? GetEntry()
        => m_state.GetValueOrDefault(ENTRY_KEY) as (CancellationTokenSource, CountdownEvent, Dictionary<object, int>)?;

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
                    stop.Cancel();
                    lock (state)
                    {
                        outstanding.Signal();
                    }
                }
                if (!outstanding.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("Outstanding child processes did not exit during Jobs shutdown.");
                }

                lock (state)
                {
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
