using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inno.Build.Toolchains;
using Inno.Core.Jobs;

namespace Inno.Tooling.Validation;

internal sealed class ValidationProcess
{
    private static readonly TimeSpan TEST_STALL_TIMEOUT = TimeSpan.FromMinutes(15);
    private readonly DotNetSdkEnvironment m_environment = new();

    internal async Task<string> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        string directory,
        string? log,
        string? input = null,
        string? progressFile = null,
        bool allowParallelism = true,
        CancellationToken cancellationToken = default
    ) {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = input is not null,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (input is not null)
        {
            start.StandardInputEncoding = new UTF8Encoding(false);
        }
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        bool dotnet = Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        if (dotnet)
        {
            foreach (KeyValuePair<string, string?> pair in m_environment.Create(executable))
            {
                if (pair.Value is null)
                {
                    start.Environment.Remove(pair.Key);
                }
                else
                {
                    start.Environment[pair.Key] = pair.Value;
                }
            }
        }
        using TextWriter? writer = log is null ? null : TextWriter.Synchronized(new StreamWriter(
            new FileStream(log, FileMode.CreateNew, FileAccess.Write, FileShare.Read),
            new UTF8Encoding(false)
        ) { AutoFlush = true });
        await using OwnedProcess child = await JobResourceManager.instance.StartToolProcessAsync(
            start,
            allowParallelism: dotnet && allowParallelism,
            cancellationToken: cancellationToken
        ).ConfigureAwait(false);
        Process process = child.process;
        Stopwatch elapsed = Stopwatch.StartNew();
        long characters = 0;
        long lastOutput = Stopwatch.GetTimestamp();
        string excerpt = string.Empty;
        var progressSync = new object();
        using var progressStop = new CancellationTokenSource();
        using CancellationTokenSource? stalled = progressFile is null
                                                 ? null
                                                 : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        stalled?.CancelAfter(TEST_STALL_TIMEOUT);
        Task progress = log is null ? Task.CompletedTask : ReportProgressAsync();
        Task<string> output = DrainAsync(process.StandardOutput);
        Task<string> errors = DrainAsync(process.StandardError);
        try
        {
            await child.DrainAsync([output, errors, WriteInputAsync()], stalled?.Token ?? cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stalled?.IsCancellationRequested == true && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"No test progress for {TEST_STALL_TIMEOUT}; stopped process tree pid={process.Id}. See {log}.");
        }
        finally
        {
            progressStop.Cancel();
            await progress.ConfigureAwait(false);
        }
        if (log is not null)
        {
            Console.WriteLine(
                $"Process exited: {Path.GetFileName(log)}; pid={process.Id}; exit={process.ExitCode}; elapsed={elapsed.Elapsed.TotalSeconds:F1}s."
            );
        }
        if (process.ExitCode != 0)
        {
            string failure = log is null
                             ? errors.Result + "\n" + output.Result
                             : $"Full process output: {log}\n{FailureExcerpt(errors.Result)}\n{FailureExcerpt(output.Result)}";
            throw new InvalidOperationException($"{executable} exited with {process.ExitCode}: {failure}");
        }
        return output.Result;

        async Task WriteInputAsync()
        {
            if (input is null) return;

            await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
        }

        // A failed union is referenced by every affected owner. Preserve its full output once in the log,
        // while keeping receipts bounded and retaining both the first diagnostic and the final summary.
        static string FailureExcerpt(string content)
            => content.Length <= 2048
               ? content
               : content[..1024] + "\n[Full output retained in the process log]\n" + content[^1024..];

        async Task<string> DrainAsync(StreamReader reader)
        {
            var content = new StringBuilder();
            var buffer = new char[4096];
            int count;
            while ((count = await reader.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) != 0)
            {
                // Logs preserve the complete output on disk. Keep just the failure excerpt in memory.
                if (log is not null && content.Length + count > 4096)
                {
                    content.Append(buffer, 0, count);
                    content.Remove(2048, content.Length - 4096);
                }
                else
                {
                    const int MAX_CAPTURE_BYTES = 64 * 1024 * 1024;
                    if (content.Length + count > MAX_CAPTURE_BYTES / sizeof(char))
                    {
                        throw new InvalidDataException($"Validation output exceeded {MAX_CAPTURE_BYTES} bytes.");
                    }
                    content.Append(buffer, 0, count);
                }
                if (log is not null)
                {
                    lock (progressSync)
                    {
                        characters += count;
                        lastOutput = Stopwatch.GetTimestamp();
                        var tail = new StringBuilder(Math.Min(count, 200));
                        for (int index = Math.Max(0, count - 200); index < count; index++)
                        {
                            tail.Append(char.IsControl(buffer[index]) ? ' ' : buffer[index]);
                        }
                        excerpt = tail.ToString().Trim();
                    }
                }
                if (writer is not null)
                {
                    await writer.WriteAsync(buffer.AsMemory(0, count), CancellationToken.None).ConfigureAwait(false);
                }
            }
            return content.ToString();
        }

        async Task ReportProgressAsync()
        {
            Console.WriteLine(
                $"Process started: {Path.GetFileName(log)}; executable={Path.GetFileName(executable)}; pid={process.Id}; log={log}."
            );
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            long previous = ProgressLength();
            long lastProgress = Stopwatch.GetTimestamp();
            try
            {
                while (await timer.WaitForNextTickAsync(progressStop.Token).ConfigureAwait(false))
                {
                    string activity;
                    lock (progressSync)
                    {
                        activity = $"outputCharacters={characters}; lastOutputAge={Stopwatch.GetElapsedTime(lastOutput).TotalSeconds:F1}s; lastOutputExcerpt={excerpt}";
                    }
                    string cpu;
                    try
                    {
                        process.Refresh();
                        cpu = process.TotalProcessorTime.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture)
                              + "s";
                    }
                    catch (Exception failure) when (failure is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        cpu = "unavailable";
                    }
                    // Only test results renew the deadline. Jobs must stop the tree while the host still owns its children.
                    if (stalled is not null)
                    {
                        long current = ProgressLength();
                        if (current > previous)
                        {
                            previous = current;
                            lastProgress = Stopwatch.GetTimestamp();
                            stalled.CancelAfter(TEST_STALL_TIMEOUT);
                        }
                        activity = $"testProgressAge={Stopwatch.GetElapsedTime(lastProgress).TotalSeconds:F1}s; " + activity;
                    }
                    Console.WriteLine(
                        $"Process active: {Path.GetFileName(log)}; pid={process.Id}; elapsed={elapsed.Elapsed.TotalSeconds:F1}s; parentCpu={cpu}; {activity}"
                    );
                }
            }
            catch (OperationCanceledException) when (progressStop.IsCancellationRequested) { }
        }

        long ProgressLength() => progressFile is not null && new FileInfo(progressFile) is { Exists: true } file ? file.Length : 0;
    }
}
