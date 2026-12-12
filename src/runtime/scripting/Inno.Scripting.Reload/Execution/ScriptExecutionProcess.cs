using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Inno.Scripting.Execution;

namespace Inno.Scripting.Reload;

internal sealed class ScriptExecutionProcess
{
    private static readonly TimeSpan GRACEFUL_EXIT_TIMEOUT = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan FORCED_EXIT_TIMEOUT = TimeSpan.FromSeconds(5);

    private readonly object m_exitSync = new();
    private readonly Process m_process;
    private readonly NamedPipeServerStream m_pipe;
    private readonly byte[] m_secret;
    private bool m_released;

    private ScriptExecutionProcess(
        Process process,
        NamedPipeServerStream pipe,
        byte[] secret
    ) {
        m_process = process;
        m_pipe = pipe;
        m_secret = secret;
    }

    internal bool hasExited
    {
        get
        {
            lock (m_exitSync)
            {
                return m_released || m_process.HasExited;
            }
        }
    }

    internal async ValueTask<ScriptExecutionChannel> ConnectAsync(
        ScriptExecutionIdentity identity,
        CancellationToken cancellationToken
    ) {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ScriptExecutionWorker.STARTUP_TIMEOUT);
        try
        {
            await m_pipe.WaitForConnectionAsync(timeout.Token).ConfigureAwait(false);
            var channel = new ScriptExecutionChannel(m_pipe, m_pipe);
            await ScriptExecutionHandshake.InitiateAsync(channel, identity, m_secret, timeout.Token).ConfigureAwait(false);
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
        }
        m_pipe.Dispose();
        CryptographicOperations.ZeroMemory(m_secret);
        using var gracefulExit = new CancellationTokenSource(GRACEFUL_EXIT_TIMEOUT);
        try
        {
            await m_process.WaitForExitAsync(gracefulExit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (gracefulExit.IsCancellationRequested)
        {
            try
            {
                m_process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) when (m_process.HasExited)
            {
                // Exit raced the termination request.
            }
            using var forcedExit = new CancellationTokenSource(FORCED_EXIT_TIMEOUT);
            try
            {
                await m_process.WaitForExitAsync(forcedExit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException failure) when (forcedExit.IsCancellationRequested)
            {
                throw new TimeoutException("The script execution worker did not exit after termination.", failure);
            }
        }
        lock (m_exitSync)
        {
            m_released = true;
            m_process.Dispose();
        }
    }

    internal static ScriptExecutionProcess Start(ProcessStartInfo launch)
    {
        string pipeName = Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.InOut,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            ScriptExecutionWorker.PIPE_OPTIONS
        );
        byte[] secret = RandomNumberGenerator.GetBytes(HMACSHA256.HashSizeInBytes);
        try
        {
            launch.UseShellExecute = false;
            launch.ArgumentList.Add(ScriptExecutionWorker.ARGUMENT);
            launch.Environment[ScriptExecutionWorker.PIPE_VARIABLE] = pipeName;
            launch.Environment[ScriptExecutionWorker.SECRET_VARIABLE] = Convert.ToHexString(secret);
            Process process = Process.Start(launch) ?? throw new InvalidOperationException("The script execution role did not start.");
            return new ScriptExecutionProcess(process, pipe, secret);
        }
        catch
        {
            CryptographicOperations.ZeroMemory(secret);
            pipe.Dispose();
            throw;
        }
        finally
        {
            launch.Environment.Remove(ScriptExecutionWorker.PIPE_VARIABLE);
            launch.Environment.Remove(ScriptExecutionWorker.SECRET_VARIABLE);
        }
    }
}
