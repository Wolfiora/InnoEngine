using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Automation;

/// <summary>
/// Runs requests against an existing Editor session's local automation endpoint.
/// </summary>
public sealed partial class EditorCliApplication
{
    private readonly EditorCliParser m_editorCliParser = new();
    private readonly EditorAutomationSessions m_editorAutomationSessions = new();
    private readonly EditorAutomationProtocol m_editorAutomationProtocol = new();
    private readonly EditorAutomationOperations m_editorAutomationOperations = new();

    /// <summary>
    /// Lists running sessions or executes requests over an attached connection.
    /// </summary>
    /// <param name="arguments">
    /// <c>sessions list</c> or <c>attach --session</c>; attach requires exactly one of
    /// <c>--file</c>, <c>--stdio</c> and <c>--mcp</c>.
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
    /// Cancels connection and command I/O.
    /// </param>
    /// <returns>
    /// Zero for successful requests, one for execution failure, or two for invalid input or cancellation.
    /// </returns>
    /// <remarks>
    /// This client never saves document changes implicitly.
    /// Input may omit session/request identities; supplied identities are preserved and never rebound across sessions.
    /// </remarks>
    public async Task<int> RunAsync(
        string[] arguments,
        TextReader input,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            EditorCliOptions options = m_editorCliParser.Parse(arguments);
            return await ExecuteAsync(options, input, output, error, cancellationToken);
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
    }

    private async Task<int> ExecuteAsync(
        EditorCliOptions options,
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
        EditorAutomationSession session = m_editorAutomationSessions.Discover(options.discovery).SingleOrDefault(candidate => (
            candidate.sessionID == options.sessionID
        )) ?? throw new InvalidOperationException("The selected Editor session has no discovery record.");
        using EditorAutomationClient client = await ConnectAsync(session, options.timeout, cancellationToken);
        await error.WriteLineAsync($"Editor session: {session.sessionID:D}; project: {session.projectDirectory}");
        if (fileRequest is not null)
        {
            return await SendAsync(fileRequest, client, options.timeout, output, cancellationToken);
        }
        var reader = new EditorCliMessageReader(input);
        if (options.mcp)
        {
            return await ServeMcpAsync(reader, client, options.timeout, output, cancellationToken);
        }
        int result = 0;
        while (true)
        {
            string? line = await reader.ReadAsync(cancellationToken);
            if (line is null)
            {
                return result;
            }
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }
            EditorAutomationRequest request = m_editorAutomationProtocol.ReadRequest(Encoding.UTF8.GetBytes(line));
            result = Math.Max(result, await SendAsync(request, client, options.timeout, output, cancellationToken));
        }
    }

    private async Task<EditorAutomationClient> ConnectAsync(
        EditorAutomationSession session,
        TimeSpan timeout,
        CancellationToken cancellationToken
    ) {
        using CancellationTokenSource startup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        startup.CancelAfter(timeout);
        return await m_editorAutomationSessions.ConnectAsync(session, startup.Token);
    }
}
