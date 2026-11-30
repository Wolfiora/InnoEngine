using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Inno.Editor.Automation.Integration.Tests;

internal sealed class CliProcess : IAsyncDisposable
{
    private readonly Process m_process;
    private readonly Task<string> m_errors;

    internal CliProcess(params string[] arguments)
    {
        string assembly = typeof(CliProcess).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "Inno.Testing.EditorCli").Value!;
        Assert.True(File.Exists(assembly), assembly);
        string dependencies = File.ReadAllText(Path.ChangeExtension(assembly, ".deps.json"));
        Assert.DoesNotContain("Inno.Editor.Hosting.Desktop", dependencies, StringComparison.Ordinal);
        var start = new ProcessStartInfo(dotnet)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(assembly);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        m_process = Process.Start(start) ?? throw new InvalidOperationException("The CLI process did not start.");
        m_errors = m_process.StandardError.ReadToEndAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (!m_process.HasExited)
        {
            m_process.StandardInput.Close();
            try
            {
                await m_process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            }
            catch (TimeoutException)
            {
                m_process.Kill(entireProcessTree: true);
                await m_process.WaitForExitAsync();
            }
        }
        _ = await m_errors;
        m_process.Dispose();
    }

    internal static string dotnet
        => Path.GetFullPath(
            Path.Combine(
                RuntimeEnvironment.GetRuntimeDirectory(),
                "..",
                "..",
                "..",
                OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"
            )
        );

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
        string? line = await m_process.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromMinutes(2));
        Assert.True(line is not null, line is null ? await m_errors : string.Empty);
        using JsonDocument document = JsonDocument.Parse(line!);
        return document.RootElement.Clone();
    }

    internal async Task<string> FinishAsync(int expectedExit = 0)
    {
        m_process.StandardInput.Close();
        await m_process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(35));
        string errors = await m_errors;
        Assert.True(m_process.ExitCode == expectedExit, $"Exit {m_process.ExitCode}: {errors}");
        return errors;
    }
}
