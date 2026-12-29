using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

internal sealed class ScriptExecutionProcess
{
    private static readonly TimeSpan GRACEFUL_EXIT_TIMEOUT = TimeSpan.FromMilliseconds(300);

    private readonly object m_exitSync = new();
    private readonly OwnedProcess m_process;
    private readonly NamedPipeServerStream m_pipe;
    private readonly NamedPipeServerStream m_recoveryPipe;
    private readonly byte[] m_secret;
    private Action? m_retirePresentation;
    private bool m_retiring;
    private bool m_released;

    private ScriptExecutionProcess(
        ProcessStartInfo launch,
        object admissionGroup
    ) {
        string pipeName = Guid.NewGuid().ToString("N");
        byte[] secret = RandomNumberGenerator.GetBytes(2 * HMACSHA256.HashSizeInBytes);
        try
        {
            m_pipe = OpenPipe(pipeName);
            m_recoveryPipe = OpenPipe(pipeName + ScriptExecutionWorker.RECOVERY_SUFFIX);
            launch.UseShellExecute = false;
            launch.ArgumentList.Add(ScriptExecutionWorker.ARGUMENT);
            launch.Environment[ScriptExecutionWorker.PIPE_VARIABLE] = pipeName;
            launch.Environment[ScriptExecutionWorker.SECRET_VARIABLE] = Convert.ToHexString(secret);
            m_process = JobResourceManager.instance.StartProcess(launch, admissionGroup);
            m_secret = secret;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(secret);
            m_recoveryPipe?.Dispose();
            m_pipe?.Dispose();
            throw;
        }
        finally
        {
            launch.Environment.Remove(ScriptExecutionWorker.PIPE_VARIABLE);
            launch.Environment.Remove(ScriptExecutionWorker.SECRET_VARIABLE);
        }
    }

    internal ScriptExecutionChannel recovery { get; private set; } = null!;

    internal bool hasExited => CheckProcess(out _) != ScriptExecutionFailure.None;

    internal ScriptExecutionFailure CheckProcess(out string? detail)
    {
        lock (m_exitSync)
        {
            detail = null;
            if (m_retiring)
            {
                return ScriptExecutionFailure.Retired;
            }
            if (!m_process.exit.IsCompleted && !m_process.process.HasExited)
            {
                return ScriptExecutionFailure.None;
            }
            detail = $"Worker PID {m_process.process.Id} exited with code {m_process.process.ExitCode}.";
            return ScriptExecutionFailure.ProcessExited;
        }
    }

    internal async ValueTask<ScriptExecutionChannel> ConnectAsync(
        ScriptExecutionIdentity identity,
        Action<ScriptExecutionIdentity, Process, ReadOnlyMemory<byte>>? receivePresentation,
        Action<ScriptExecutionIdentity>? retirePresentation,
        CancellationToken cancellationToken
    ) {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ScriptExecutionWorker.STARTUP_TIMEOUT);
        try
        {
            await m_pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            var channel = new ScriptExecutionChannel(m_pipe, m_pipe);
            var handshake = new ScriptExecutionHandshake();
            int size = HMACSHA256.HashSizeInBytes;
            await handshake.InitiateAsync(channel, identity, m_secret.AsMemory(0, size), timeout.Token).ConfigureAwait(false);
            await m_recoveryPipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            recovery = new ScriptExecutionChannel(m_recoveryPipe, m_recoveryPipe);
            await handshake.InitiateAsync(recovery, identity, m_secret.AsMemory(size), timeout.Token).ConfigureAwait(false);
            if (receivePresentation is not null)
            {
                channel.ReceivePresentation(payload =>
                {
                    lock (m_exitSync)
                    {
                        if (!m_retiring)
                        {
                            receivePresentation(identity, m_process.process, payload);
                        }
                    }
                });
            }
            if (retirePresentation is not null)
            {
                m_retirePresentation = () => retirePresentation(identity);
            }
            return channel;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(m_secret);
        }
    }

    internal async Task RetireAsync()
    {
        lock (m_exitSync)
        {
            if (m_released)
            {
                return;
            }
            // Stop handle duplication before closing the pipe. A failed retirement
            // can be retried until Jobs has confirmed the worker exit.
            m_retiring = true;
        }
        m_recoveryPipe.Dispose();
        m_pipe.Dispose();
        CryptographicOperations.ZeroMemory(m_secret);
        try
        {
            await m_process.exit.WaitAsync(GRACEFUL_EXIT_TIMEOUT).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Jobs owns termination and exit confirmation after cooperative shutdown expires.
        }
        await m_process.DisposeAsync().ConfigureAwait(false);
        Action? retirePresentation;
        lock (m_exitSync)
        {
            retirePresentation = m_retirePresentation;
            m_retirePresentation = null;
            m_released = true;
        }
        retirePresentation?.Invoke();
    }

    internal static ScriptExecutionProcess Start(
        ProcessStartInfo launch,
        object admissionGroup
    ) => new(launch, admissionGroup);

    private static NamedPipeServerStream OpenPipe(string name)
        => new(
            name,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            ScriptExecutionWorker.PIPE_OPTIONS
        );
}
