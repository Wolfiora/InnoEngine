using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;

namespace Inno.Scripting.Compiler;

/// <summary>
/// Owns a single project worker launched through the current executable and its private inherited pipes.
/// </summary>
public sealed class ScriptRoleClient : IDisposable, IAsyncDisposable
{
    private const int MAX_COMPILER_QUOTA = 4;
    private const int OTHER_ROLE_CAPACITY = 8;

    private readonly object m_sync = new();
    private readonly ScriptWorkerRole m_role;
    private readonly string m_directory;
    private readonly Guid m_session;
    private readonly string? m_entryAssembly;
    private readonly object m_admissionGroup;
    private OwnedProcess? m_worker;
    private ScriptRoleConnection? m_connection;
    private CancellationTokenSource? m_admission;
    private Task m_retirement = Task.CompletedTask;
    private long m_revision;
    private bool m_busy;
    private bool m_disposed;

    /// <summary>
    /// Creates an unstarted worker for one session and capability.
    /// </summary>
    /// <param name="role">
    /// The only capability available on this connection.
    /// </param>
    /// <param name="projectDirectory">
    /// The project root shared with the child.
    /// </param>
    /// <param name="sessionID">
    /// The unique lifetime of this project session.
    /// </param>
    /// <param name="entryAssembly">
    /// Optional absolute managed entry assembly for hosts composed separately from the calling executable.
    /// </param>
    /// <param name="admissionGroup">
    /// The optional reference identity shared by children that must be retained together.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The role, root or session is invalid.
    /// </exception>
    public ScriptRoleClient(
        ScriptWorkerRole role,
        string projectDirectory,
        Guid sessionID,
        string? entryAssembly = null,
        object? admissionGroup = null
    ) {
        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(nameof(role));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        if (sessionID == Guid.Empty)
        {
            throw new ArgumentException("A worker session must be nonempty.", nameof(sessionID));
        }

        if (entryAssembly is not null && !Path.IsPathFullyQualified(entryAssembly))
        {
            throw new ArgumentException("The scripting entry assembly requires an absolute path.", nameof(entryAssembly));
        }
        m_entryAssembly = entryAssembly;
        m_admissionGroup = admissionGroup ?? new object();
        m_role = role;
        m_directory = Path.GetFullPath(projectDirectory);
        m_session = sessionID;
    }

    /// <summary>
    /// Gets the current child process ID, or null between launches.
    /// </summary>
    public int? processID
    {
        get
        {
            lock (m_sync)
            {
                return m_worker is { exit.IsCompleted: false } ? m_worker.process.Id : null;
            }
        }
    }

    /// <summary>
    /// Sends one operation and accepts only its authenticated reply. Transport faults retire the child.
    /// </summary>
    /// <param name="revision">
    /// A positive, nondecreasing project revision.
    /// </param>
    /// <param name="payload">
    /// Up to 64 MiB of immutable request bytes.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the exchange and retires the connection.
    /// </param>
    /// <returns>
    /// The authenticated reply bytes.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Another exchange is active or the revision is stale.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A frame exceeded its limits or did not authenticate.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The exchange was canceled or exceeded its three-minute budget.
    /// </exception>
    public Task<byte[]> RequestAsync(
        long revision,
        byte[] payload,
        CancellationToken cancellationToken = default
    ) => RequestInteractiveAsync(revision, payload, null, cancellationToken);

    /// <summary>
    /// Keeps a worker and its deadline reserved while it requests inputs for one operation.
    /// </summary>
    /// <param name="revision">
    /// The generation that owns the operation and every continuation.
    /// </param>
    /// <param name="payload">
    /// Initial request bytes.
    /// </param>
    /// <param name="answer">
    /// Supplies a continuation for an input request or null when the worker has finished.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the entire operation and retires its connection.
    /// </param>
    /// <returns>
    /// The final reply from the original worker.
    /// </returns>
    public async Task<byte[]> RequestInteractiveAsync(
        long revision,
        byte[] payload,
        Func<byte[], byte[]?>? answer,
        CancellationToken cancellationToken
    ) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        ArgumentNullException.ThrowIfNull(payload);
        if (payload.Length > ScriptRoleConnection.LIMIT)
        {
            throw new InvalidDataException("The role request is too large.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(ScriptRoleConnection.TIMEOUT_SECONDS));
        Task previousExit;
        lock (m_sync)
        {
            ObjectDisposedException.ThrowIf(m_disposed, this);
            if (m_busy || revision < m_revision)
            {
                throw new InvalidOperationException($"The {m_role} channel cannot admit revision {revision}.");
            }
            m_busy = true;
            m_admission = timeout;
            m_revision = revision;
            previousExit = m_worker?.exit.IsCompleted == true ? RetireLockedAsync() : m_retirement;
        }

        ProcessComputeLease? compute = null;
        OwnedProcess? active = null;
        try
        {
            await previousExit.ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            if (m_role == ScriptWorkerRole.Compiler)
            {
                JobResourceManager jobs = JobResourceManager.instance;
                // Keep lifetime slots for SDK evaluation, Authoring, ProjectTests and reload workers.
                int limit = Math.Clamp(jobs.processCapacity - OTHER_ROLE_CAPACITY, 1, MAX_COMPILER_QUOTA);
                compute = await jobs.AcquireProcessComputeAsync(nameof(ScriptWorkerRole.Compiler), limit, timeout.Token)
                    .ConfigureAwait(false);
                await MatchQuotaAsync(compute.quota).ConfigureAwait(false);
            }

            ScriptRoleConnection connection;
            bool starting;
            lock (m_sync)
            {
                m_admission = null;
                ObjectDisposedException.ThrowIf(m_disposed, this);
                timeout.Token.ThrowIfCancellationRequested();
                starting = m_connection is null;
                connection = m_connection ??= Launch(compute?.quota ?? 1, timeout.Token);
                active = m_worker;
            }
            using CancellationTokenRegistration abort = timeout.Token.Register(Interrupt);
            if (starting)
            {
                await connection.ConnectAsync(m_session, timeout.Token).ConfigureAwait(false);
            }

            long deadline = DateTime.UtcNow.AddSeconds(ScriptRoleConnection.TIMEOUT_SECONDS).Ticks;
            var ticket = new ScriptRoleConnection.Ticket(revision, deadline);
            while (true)
            {
                await connection.SendAsync(ticket, payload, response: false, timeout.Token).ConfigureAwait(false);
                ScriptRoleConnection.Message? reply = await connection.ReceiveAsync(true, timeout.Token).ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested();
                if (reply is null || reply.ticket != ticket)
                {
                    throw new InvalidDataException("The worker reply is missing or belongs to a different request.");
                }
                if (answer?.Invoke(reply.payload) is not { } continuation)
                {
                    return reply.payload;
                }
                payload = continuation;
            }
        }
        catch
        {
            Task retirement;
            lock (m_sync)
            {
                retirement = RetireLockedAsync();
            }
            try
            {
                await retirement.ConfigureAwait(false);
            }
            catch
            {
                if (compute is not null && active is not null)
                {
                    // A timed-out termination still owns compute until the exit observer confirms retirement.
                    _ = ReleaseAfterExitAsync(active, compute);
                    compute = null;
                }
                throw;
            }
            timeout.Token.ThrowIfCancellationRequested();
            throw;
        }
        finally
        {
            compute?.Dispose();
            lock (m_sync)
            {
                m_admission = null;
                m_busy = false;
            }
        }
    }

    /// <summary>
    /// Stops admission and waits for confirmed worker exit. Repeated calls have no effect.
    /// </summary>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    /// <summary>
    /// Stops admission and shares the pending process exit with any interrupted exchange.
    /// </summary>
    /// <returns>
    /// Completion after Jobs confirms exit and the client releases its connection.
    /// </returns>
    /// <exception cref="TimeoutException">
    /// Jobs could not confirm exit within its shutdown budget. The client retains the worker for a retry.
    /// </exception>
    public ValueTask DisposeAsync()
    {
        lock (m_sync)
        {
            m_disposed = true;
            m_admission?.Cancel();
            return new ValueTask(RetireLockedAsync());
        }
    }

    internal IDisposable RetainForProcessAdmission() => JobResourceManager.instance.RetainProcessGroupForAdmission(m_admissionGroup);

    internal Task RetireWhenIdleAsync()
    {
        lock (m_sync)
        {
            return m_busy ? Task.CompletedTask : RetireLockedAsync();
        }
    }

    private async Task ReleaseAfterExitAsync(
        OwnedProcess worker,
        ProcessComputeLease compute
    ) {
        await worker.exit.ConfigureAwait(false);
        compute.Dispose();
    }

    // The CLR reads the processor limit at startup. Resize only between requests.
    private Task MatchQuotaAsync(int quota)
    {
        lock (m_sync)
        {
            return m_worker is not null && m_worker.quota != quota ? RetireLockedAsync() : m_retirement;
        }
    }

    private ScriptRoleConnection Launch(
        int quota,
        CancellationToken cancellationToken
    ) {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Missing Editor executable.");
        bool managedHost = string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase);
        var start = new ProcessStartInfo(m_entryAssembly is null || managedHost ? executable : "dotnet")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        if (m_entryAssembly is not null || managedHost)
        {
            start.ArgumentList.Add(m_entryAssembly ?? Assembly.GetEntryAssembly()!.Location);
        }
        string argument = m_role switch
        {
            ScriptWorkerRole.Compiler => "--script-compiler",
            ScriptWorkerRole.Authoring => "--script-authoring",
            ScriptWorkerRole.ProjectTests => "--script-project-tests",
            _ => throw new InvalidOperationException("Unknown scripting role.")
        };
        start.ArgumentList.Add(argument);
        start.ArgumentList.Add(m_directory);
        byte[] secret = RandomNumberGenerator.GetBytes(HMACSHA256.HashSizeInBytes);
        start.Environment[ScriptRoleConnection.SECRET_NAME] = Convert.ToBase64String(secret);
        try
        {
            m_worker = JobResourceManager.instance.StartProcess(start, m_admissionGroup, quota, cancellationToken);
            return new ScriptRoleConnection(
                m_worker.process.StandardOutput.BaseStream,
                m_worker.process.StandardInput.BaseStream,
                m_role,
                m_directory,
                secret,
                m_entryAssembly
            );
        }
        catch
        {
            CryptographicOperations.ZeroMemory(secret);
            throw;
        }
        finally
        {
            start.Environment.Remove(ScriptRoleConnection.SECRET_NAME);
        }
    }

    private void Interrupt()
    {
        lock (m_sync)
        {
            // Cancellation can run on the Editor thread. The exchange observes the exit task.
            _ = RetireLockedAsync();
        }
    }

    private Task RetireLockedAsync()
    {
        if (m_worker is not null && m_retirement.IsCompleted)
        {
            m_retirement = ReleaseAsync(m_worker);
        }
        return m_retirement;
    }

    private async Task ReleaseAsync(OwnedProcess worker)
    {
        try
        {
            await worker.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception) when (m_role == ScriptWorkerRole.Authoring && !worker.exit.IsCompleted)
        {
            // The authoring shutdown job retains the deployment and slot until actual exit.
            await worker.exit.ConfigureAwait(false);
            await worker.DisposeAsync().ConfigureAwait(false);
        }
        lock (m_sync)
        {
            m_worker = null;
            m_connection?.Dispose();
            m_connection = null;
        }
    }
}
