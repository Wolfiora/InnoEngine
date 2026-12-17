using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Jobs;
using Inno.Editor.Automation;

namespace InnoEngine.Editor;

/// <summary>
/// Hands a selected project to the matching Editor product with its own project lease and graphics device.
/// </summary>
internal sealed class EditorProjectLauncher(string[] arguments)
{
    private readonly EditorAutomationSessions m_editorAutomationSessions = new();

    internal Task LaunchAsync(
        string directory,
        CancellationToken cancellationToken
    ) => JobResourceManager.instance.RunIOAsync(() => OpenAsync(directory, cancellationToken), cancellationToken);

    private async Task OpenAsync(
        string directory,
        CancellationToken cancellationToken
    ) {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The Editor executable path is unavailable.");
        // The previous Editor's terminal can close as soon as the handoff completes.
        // Keep the new desktop independent of that console and its close signal.
        var start = new ProcessStartInfo(executable) { CreateNoWindow = true };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add(typeof(Program).Assembly.Location);
        }
        start.ArgumentList.Add(directory);
        for (int index = 1; index + 1 < arguments.Length; index += 2)
        {
            if (arguments[index] is "--graphics-api" or "--native-dependencies")
            {
                start.ArgumentList.Add(arguments[index]);
                start.ArgumentList.Add(arguments[index + 1]);
            }
        }

        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            DateTimeOffset launchedAt = DateTimeOffset.UtcNow;
            await using OwnedProcess candidate = JobResourceManager.instance.StartEntry(start, deadline.Token);
            await WaitForEditorAsync(candidate, directory, launchedAt, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            candidate.TransferToIndependentEntry();
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The new Editor did not finish opening the project within two minutes.", exception);
        }
    }

    private async Task WaitForEditorAsync(
        OwnedProcess candidate,
        string directory,
        DateTimeOffset launchedAt,
        CancellationToken cancellationToken
    ) {
        int processID = candidate.process.Id;
        while (!candidate.exit.IsCompleted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (EditorAutomationSession session in m_editorAutomationSessions.Discover(EditorAutomationSessions.defaultDirectory))
            {
                if (session.processID != processID || session.startedAt < launchedAt
                    || !string.Equals(
                        Path.TrimEndingDirectorySeparator(session.projectDirectory),
                        Path.TrimEndingDirectorySeparator(directory),
                        StringComparison.Ordinal
                    )
                ) {
                    continue;
                }
                using EditorAutomationClient client = await EditorAutomationClient.ConnectAsync(session, cancellationToken)
                    .ConfigureAwait(false);
                // The handshake runs on the transport. A catalog request also requires the project owner to pump a frame.
                EditorAutomationResponse response = await client.SendAsync(new EditorAutomationRequest
                {
                    sessionID = session.sessionID,
                    requestID = Guid.NewGuid(),
                    operation = "queries"
                }, cancellationToken).ConfigureAwait(false);
                if (response.status != "Succeeded")
                {
                    throw new IOException($"The new Editor rejected the catalog request. {response.message}");
                }
                return;
            }
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }
        int code = await candidate.exit.ConfigureAwait(false);
        throw new IOException($"The new Editor exited during startup with code {code}.");
    }
}
