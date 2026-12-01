using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Inno.Core.Execution;

namespace Inno.Editor.Automation;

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
    /// <param name="openProject">
    /// Optional synchronous product factory. Called only by run on its owner thread before asynchronous preparation.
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
        Func<EditorCliHostRequest, CancellationToken, IEditorCliSession>? openProject,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        return OwnerThreadExecution.Run(async () =>
        {
            try
            {
                EditorCliOptions options = EditorCliOptions.Parse(arguments);
                return await RunAsync(options, openProject, input, output, error, cancellationToken);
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
        Func<EditorCliHostRequest, CancellationToken, IEditorCliSession>? openProject,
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
        IEditorCliSession? host = null;
        EditorAutomationClient? client = null;
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Exception? operationFailure = null;
        try
        {
            EditorAutomationSession session;
            using (CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
            {
                startup.CancelAfter(options.timeout);
                if (options.command == "run")
                {
                    if (openProject is null)
                    {
                        throw new ArgumentException("Run requires the --headless product mode.");
                    }
                    host = openProject(new EditorCliHostRequest(options.project, options.dotnet, options.discovery), startup.Token);
                    await host.PrepareAsync(startup.Token);
                    session = host.session;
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
        catch (Exception exception)
        {
            operationFailure = exception;
            throw;
        }
        finally
        {
            List<Exception>? cleanupFailures = null;
            try
            {
                lifetime.Cancel();
            }
            catch (Exception exception)
            {
                (cleanupFailures ??= []).Add(exception);
            }
            try
            {
                client?.Dispose();
            }
            catch (Exception exception)
            {
                (cleanupFailures ??= []).Add(exception);
            }
            if (host is not null)
            {
                try
                {
                    var retirement = new RetirementBarrier("Editor CLI host", TimeSpan.FromSeconds(30));
                    while (!retirement.TryComplete(host.Dispose))
                    {
                        await Task.Delay(1);
                    }
                }
                catch (Exception exception)
                {
                    (cleanupFailures ??= []).Add(exception);
                }
            }
            if (cleanupFailures is { Count: 1 })
            {
                if (operationFailure is not null)
                {
                    throw new AggregateException(
                        "Editor CLI operation and shutdown failed.",
                        operationFailure,
                        cleanupFailures[0]
                    );
                }
                ExceptionDispatchInfo.Capture(cleanupFailures[0]).Throw();
            }
            if (cleanupFailures is { Count: > 1 })
            {
                if (operationFailure is not null)
                {
                    cleanupFailures.Insert(0, operationFailure);
                }
                throw new AggregateException("Editor CLI shutdown failed while retiring all owners.", cleanupFailures);
            }
        }
    }
}
