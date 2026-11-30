using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;
using Inno.Editor.Automation;
using Inno.Editor.Scripting;

namespace Inno.Editor.Hosting;

/// <summary>
/// Runs windowless or attached Editor requests through the same local automation endpoint used by desktop clients.
/// </summary>
public static partial class EditorCliApplication
{
    /// <summary>
    /// Owns command execution and a windowless host when requested, then drains its resources before returning.
    /// </summary>
    /// <param name="arguments">
    /// sessions list, run --project, or attach --session; run and attach require exactly one of --file and --stdio.
    /// </param>
    /// <param name="createHostOptions">
    /// Product-selected metadata and compiler composition. Called only by run on its owner thread.
    /// </param>
    /// <param name="input">
    /// Borrowed cancellation-aware line input for stdio requests. Each line is one bounded JSON request.
    /// </param>
    /// <param name="output">
    /// Borrowed writer receiving only newline-delimited protocol responses.
    /// </param>
    /// <param name="error">
    /// Borrowed writer receiving session announcements and command failures.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels admission, compilation or I/O; retirement still drains independently before returning.
    /// </param>
    /// <returns>
    /// Zero for successful requests, one for execution failure, or two for invalid input or cancellation.
    /// </returns>
    /// <remarks>
    /// This is a blocking process boundary using Core owner-thread execution. It never saves document changes implicitly.
    /// Input may omit session/request identities; supplied identities are preserved and never rebound across sessions.
    /// </remarks>
    public static int Run(
        string[] arguments,
        Func<EditorCliHostRequest, EditorHostOptions> createHostOptions,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(createHostOptions);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        return OwnerThreadExecution.Run(async () =>
        {
            try
            {
                EditorCliOptions options = EditorCliOptions.Parse(arguments);
                return await RunAsync(options, createHostOptions, input, output, error, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                await error.WriteLineAsync("Editor command canceled; admitted requests may already have committed.");
                return 2;
            }
            catch (Exception exception) when (exception is ArgumentException or JsonException)
            {
                await error.WriteLineAsync(exception.Message);
                return 2;
            }
            catch (Exception exception)
            {
                await error.WriteLineAsync(exception.ToString());
                return 1;
            }
        });
    }

    private static async Task<int> RunAsync(
        EditorCliOptions options,
        Func<EditorCliHostRequest, EditorHostOptions> createHostOptions,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken
    ) {
        if (options.command == "sessions")
        {
            return await ListSessionsAsync(options, output, error, cancellationToken);
        }
        EditorAutomationRequest? fileRequest = options.file is null ? null : ReadFile(options.file);
        EditorHost? host = null;
        EditorAutomationClient? client = null;
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            EditorAutomationSession session;
            using (CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
            {
                startup.CancelAfter(options.timeout);
                if (options.command == "run")
                {
                    EditorHostOptions composition = createHostOptions(
                        new EditorCliHostRequest(options.project, options.dotnet, options.discovery)
                    );
                    if (composition.projectDirectory != options.project || composition.automationDiscoveryDirectory != options.discovery)
                    {
                        throw new InvalidOperationException("The product composition changed the requested project or endpoint directory.");
                    }
                    host = OpenHost(composition, startup.Token);
                    await PrepareScriptsAsync(host, startup.Token);
                    session = EditorAutomationSessions.Discover(options.discovery).Single(candidate => (
                        candidate.processID == Environment.ProcessId && candidate.projectDirectory == host.project.projectDirectory
                    ));
                }
                else
                {
                    session = EditorAutomationSessions.Discover(options.discovery).SingleOrDefault(candidate => (
                        candidate.sessionID == options.sessionID
                    )) ?? throw new InvalidOperationException("The selected Editor session has no discovery record.");
                }
                client = await PumpUntilAsync(EditorAutomationClient.ConnectAsync(session, startup.Token), host, startup);
            }
            await error.WriteLineAsync($"Editor session: {session.sessionID:D}; project: {session.projectDirectory}");
            if (fileRequest is not null)
            {
                return await SendAsync(fileRequest, client, host, options.timeout, output, lifetime.Token);
            }
            var reader = new EditorCliMessageReader(input);
            if (options.mcp)
            {
                return await ServeMcpAsync(reader, client, host, options.timeout, output, lifetime);
            }
            int result = 0;
            while (true)
            {
                string? line = await PumpUntilAsync(reader.ReadAsync(lifetime.Token), host, lifetime);
                if (line is null)
                {
                    return result;
                }
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                EditorAutomationRequest request = EditorAutomationProtocol.ReadRequest(Encoding.UTF8.GetBytes(line));
                result = Math.Max(result, await SendAsync(request, client, host, options.timeout, output, lifetime.Token));
            }
        }
        finally
        {
            lifetime.Cancel();
            client?.Dispose();
            if (host is not null)
            {
                var retirement = new RetirementBarrier("Editor CLI host");
                while (!retirement.TryComplete(host.Dispose))
                {
                    await Task.Delay(1);
                }
            }
        }
    }

    private static async Task PrepareScriptsAsync(
        EditorHost host,
        CancellationToken cancellationToken
    ) {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ScriptsReady(host))
            {
                return;
            }
            host.Update(0.01f);
            await Task.Delay(10, cancellationToken);
        }
    }

    private static EditorHost OpenHost(
        EditorHostOptions composition,
        CancellationToken cancellationToken
    ) {
        try
        {
            return EditorHost.Open(composition, cancellationToken);
        }
        catch (TimeoutException exception)
        {
            string sessions = string.Join(
                ", ",
                EditorAutomationSessions.Discover(composition.automationDiscoveryDirectory!)
                    .Where(session => session.projectDirectory == composition.projectDirectory)
                    .Select(static session => session.sessionID.ToString("D"))
            );
            throw new InvalidOperationException(
                $"Project '{composition.projectDirectory}' could not acquire exclusive write ownership. "
                + "Use sessions list to verify a running owner, then attach --session <id>. "
                + $"Advertised sessions: {sessions}.",
                exception
            );
        }
    }

    private static bool ScriptsReady(EditorHost host)
    {
        if (!host.interactions.TryGetModule(out IEditorScriptCompilation? scripting) || scripting is null)
        {
            throw new InvalidOperationException("The windowless product did not compose formal project scripting.");
        }
        if (scripting.state == EditorScriptCompilationState.Failed)
        {
            string diagnostics = string.Join(
                Environment.NewLine,
                scripting.lastCompilation?.diagnostics.Select(static diagnostic => (
                    $"{diagnostic.id} {diagnostic.filePath}({diagnostic.line},{diagnostic.column}): {diagnostic.message}"
                )) ?? []
            );
            throw new InvalidOperationException(
                "Project scripts could not activate: " + scripting.progress.status + Environment.NewLine + diagnostics
            );
        }
        return scripting.state == EditorScriptCompilationState.Ready;
    }
}
