using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Testing.Processes;

namespace Inno.Editor.Automation.Integration.Tests;

internal sealed class CliProcess : IAsyncDisposable
{
    private readonly Process m_process;
    private readonly Task<string> m_errors;

    internal CliProcess(params string[] arguments)
    {
        (m_process, m_errors) = new EditorExecutable().Start(redirectInput: true, arguments);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!m_process.HasExited)
            {
                try
                {
                    m_process.StandardInput.Close();
                }
                catch
                {
                    NativeProcessTestHost.TerminateIfRunning(m_process);
                    throw;
                }

                try
                {
                    await m_process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
                }
                catch (TimeoutException)
                {
                    NativeProcessTestHost.TerminateIfRunning(m_process);
                }
                catch
                {
                    if (!m_process.HasExited)
                    {
                        NativeProcessTestHost.TerminateIfRunning(m_process);
                    }
                    throw;
                }
            }

            _ = await m_errors;
        }
        finally
        {
            m_process.Dispose();
        }
    }

    internal Task<string> errorOutput => m_errors;
    internal int processID => m_process.Id;

    internal async Task<string?> ReadEditorDiagnosticsAsync(CancellationToken cancellationToken)
    {
        string request = JsonSerializer.Serialize(new { operation = "query", query = "editor/diagnostics", count = 32 });
        await m_process.StandardInput.WriteLineAsync(request.AsMemory(), cancellationToken);
        await m_process.StandardInput.FlushAsync(cancellationToken);
        return await m_process.StandardOutput.ReadLineAsync(cancellationToken);
    }

    internal async Task WriteAsync(object message)
    {
        await m_process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message));
        await m_process.StandardInput.FlushAsync();
    }

    internal async Task<JsonElement> SendAsync(object request)
    {
        await m_process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(request));
        await m_process.StandardInput.FlushAsync();
        return await ReadAsync();
    }

    internal async Task<JsonElement> ReadAsync()
    {
        string? line = await ReadLineAsync();
        Assert.True(line is not null, line is null ? await m_errors : string.Empty);
        using JsonDocument document = JsonDocument.Parse(line!);
        return document.RootElement.Clone();
    }

    internal async Task<string?> ReadLineAsync()
        => await m_process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));

    internal async Task<JsonElement[]> ReadRemainingAsync()
    {
        string remaining = await m_process.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(35));
        return Array.ConvertAll(remaining.Split('\n', StringSplitOptions.RemoveEmptyEntries), static line =>
        {
            using JsonDocument document = JsonDocument.Parse(line);
            return document.RootElement.Clone();
        });
    }

    internal async Task<string> FinishAsync(int expectedExit = 0)
    {
        m_process.StandardInput.Close();
        await m_process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
        string errors = await m_errors;
        Assert.True(m_process.ExitCode == expectedExit, $"Exit {m_process.ExitCode}: {errors}");
        return errors;
    }

    internal async Task<byte[]> FinishAndReadRawOutputAsync()
    {
        using var output = new MemoryStream();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        Task copy = m_process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
        await Task.WhenAll(copy, FinishAsync());
        return output.ToArray();
    }
}
