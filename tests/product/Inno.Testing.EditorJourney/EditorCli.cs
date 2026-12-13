using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;

namespace Inno.Testing.EditorJourney;

/// <summary>
/// Attaches to the session published by the owned native Editor and retires the CLI before window shutdown.
/// </summary>
internal sealed class EditorCli(
    string dotnet,
    string editor,
    string project,
    CancellationToken cancellationToken
) {
    internal async Task RunAsync(
        Process host,
        string scenario
    ) {
        Guid sessionID = await DiscoverAsync(host);
        ProcessStartInfo start = Command("attach", "--session", sessionID.ToString("D"), "--stdio");
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        await using OwnedProcess client = await JobResourceManager.instance.StartProcessAsync(start, cancellationToken: cancellationToken);
        using FileStream errors = File.Create(Path.Combine(project, "Logs", "EditorCli.stderr.log"));
        Task drain = client.process.StandardError.BaseStream.CopyToAsync(errors);
        var session = new EditorSession(sessionID, client.process.StandardInput, client.process.StandardOutput, cancellationToken);
        try
        {
            string evidence = Directory.CreateDirectory(Path.Combine(project, "Library", "Acceptance")).FullName;
            if (scenario == "Lifecycle")
            {
                var lifecycle = new PanelLifecycle(session);
                await lifecycle.RunAsync(evidence);
            }
            else
            {
                var workflow = new WorkflowJourney(session);
                await workflow.RunAsync(evidence);
            }
            client.process.StandardInput.Close();
            int exitCode = await client.DrainAsync([drain], cancellationToken);
            // The CLI aggregates rejected requests into exit code 1, including expected conflicts.
            if (exitCode != session.expectedExitCode)
            {
                throw new IOException($"Attached Editor CLI exited with code {exitCode}.");
            }
        }
        catch
        {
            await client.DisposeAsync();
            await drain.WaitAsync(TimeSpan.FromSeconds(10));
            throw;
        }
    }

    private async Task<Guid> DiscoverAsync(Process host)
    {
        while (!host.HasExited)
        {
            ProcessOutput listing = await JobResourceManager.instance.RunProcessAsync(
                Command("sessions", "list"),
                cancellationToken: cancellationToken
            );
            if (listing.exitCode != 0)
            {
                throw new IOException($"Editor session discovery failed: {listing.error}");
            }
            using var lines = new StringReader(listing.output);
            while (lines.ReadLine() is string line)
            {
                CliResponse response = JsonSerializer.Deserialize<CliResponse>(line)!;
                if (response.data.GetProperty("processID").GetInt32() != host.Id)
                {
                    continue;
                }
                if (response.protocolVersion != EditorSession.PROTOCOL_VERSION || response.status != "Succeeded"
                    || response.sessionID == Guid.Empty || response.data.GetProperty("sessionID").GetGuid() != response.sessionID
                    || !Path.GetFullPath(response.data.GetProperty("projectDirectory").GetString()!).Equals(
                        project,
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal
                    )
                ) {
                    throw new InvalidDataException("Editor session handshake does not match the owned project.");
                }
                return response.sessionID;
            }
            await Task.Delay(200, cancellationToken);
        }
        throw new IOException($"Editor exited with code {host.ExitCode} before publishing its session.");
    }

    private ProcessStartInfo Command(params string[] arguments)
    {
        var start = new ProcessStartInfo(dotnet) { WorkingDirectory = project, UseShellExecute = false };
        start.ArgumentList.Add(editor);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        return start;
    }
}
