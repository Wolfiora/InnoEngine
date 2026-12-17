using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;

namespace Inno.Testing.Processes;

/// <summary>
/// Executes isolated native contracts while retaining output and bounded process cleanup.
/// </summary>
public sealed class NativeProcessTestHost
{
    private readonly ConcurrentQueue<string> m_output = new();
    private readonly ConcurrentQueue<string> m_error = new();
    private readonly TaskCompletionSource m_outputClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource m_errorClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private NativeProcessTestHost() {}

    /// <summary>
    /// Runs one contract in a separate main-thread host and reports all captured failure output.
    /// </summary>
    /// <param name="assembly">
    /// The absolute path of the executable contract assembly.
    /// </param>
    /// <param name="contract">
    /// The exact contract identifier understood by the child host.
    /// </param>
    /// <param name="timeoutMilliseconds">
    /// The positive execution budget before terminating the process tree.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The assembly or contract is empty, or the assembly path is relative.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The execution budget is not positive.
    /// </exception>
    /// <exception cref="TimeoutException">
    /// The child exceeded its execution budget; the message retains partial output and cleanup results.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The child failed, could not start, or did not drain its redirected output.
    /// </exception>
    public static void Run(
        string assembly,
        string contract,
        int timeoutMilliseconds = 90_000
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(assembly);
        ArgumentException.ThrowIfNullOrWhiteSpace(contract);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeoutMilliseconds);
        if (!Path.IsPathFullyQualified(assembly))
        {
            throw new ArgumentException("A contract assembly requires an absolute path.", nameof(assembly));
        }
        new NativeProcessTestHost().Execute(assembly, contract, timeoutMilliseconds);
    }

    /// <summary>
    /// Terminates an owned child and its descendants, waiting for the host process to exit.
    /// </summary>
    /// <param name="process">
    /// A started process owned by the current test.
    /// </param>
    /// <exception cref="TimeoutException">
    /// The process remains alive after the cleanup deadline.
    /// </exception>
    public static void TerminateIfRunning(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (process.HasExited)
        {
            return;
        }
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            return;
        }
        if (!process.WaitForExit(10_000))
        {
            throw new TimeoutException("The process tree did not exit within the cleanup budget.");
        }
    }

    private void Execute(
        string assembly,
        string contract,
        int timeoutMilliseconds
    ) {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add(assembly);
        start.ArgumentList.Add(contract);
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (
            _,
            data
        ) => Capture(data, m_output, m_outputClosed);
        process.ErrorDataReceived += (
            _,
            data
        ) => Capture(data, m_error, m_errorClosed);
        Stopwatch elapsed = Stopwatch.StartNew();
        if (!process.Start())
        {
            throw new InvalidOperationException("The native contract host did not start.");
        }
        bool timedOut;
        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            timedOut = !process.WaitForExit(timeoutMilliseconds);
        }
        catch
        {
            TerminateIfRunning(process);
            throw;
        }
        string cleanup = string.Empty;
        if (timedOut)
        {
            try
            {
                TerminateIfRunning(process);
            }
            catch (Exception failure)
            {
                cleanup = "Process cleanup failed: " + failure;
            }
        }
        bool drained = Task.WhenAll(m_outputClosed.Task, m_errorClosed.Task).Wait(TimeSpan.FromSeconds(5));
        if (timedOut || !drained || process.ExitCode != 0)
        {
            string diagnostic = $"Native contract '{contract}', PID {process.Id}, elapsed {elapsed.Elapsed}.\n"
                                + $"Command: {start.FileName} {assembly} {contract}\n"
                                + $"TimedOut={timedOut}; OutputDrained={drained}. {cleanup}\n"
                                + "stdout:\n" + string.Join(Environment.NewLine, m_output)
                                + "\nstderr:\n" + string.Join(Environment.NewLine, m_error);
            if (timedOut)
            {
                throw new TimeoutException(diagnostic);
            }
            throw new InvalidOperationException(diagnostic);
        }
    }

    private static void Capture(
        DataReceivedEventArgs data,
        ConcurrentQueue<string> destination,
        TaskCompletionSource closed
    ) {
        if (data.Data is string line)
        {
            destination.Enqueue(line);
        }
        else
        {
            closed.TrySetResult();
        }
    }
}
