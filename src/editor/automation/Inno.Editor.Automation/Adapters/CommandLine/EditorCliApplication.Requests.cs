using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Automation;

public static partial class EditorCliApplication
{
    private static async Task<int> SendAsync(
        EditorAutomationRequest request,
        EditorAutomationClient client,
        TimeSpan timeout,
        TextWriter output,
        CancellationToken cancellationToken
    ) {
        EditorAutomationResponse response = await ExchangeAsync(request, client, timeout, null, cancellationToken);
        await WriteAsync(output, response);
        return response.status is "Succeeded" or "Running" ? 0 : 1;
    }

    private static async Task<EditorAutomationResponse> ExchangeAsync(
        EditorAutomationRequest request,
        EditorAutomationClient client,
        TimeSpan timeout,
        CancellationTokenSource? requestCancellation,
        CancellationToken cancellationToken
    ) {
        if (request.sessionID != Guid.Empty && request.sessionID != client.session.sessionID)
        {
            throw new ArgumentException("The request addresses a different Editor session.");
        }
        request = request with
        {
            sessionID = client.session.sessionID,
            requestID = request.requestID == Guid.Empty ? Guid.NewGuid() : request.requestID
        };
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        operation.CancelAfter(timeout);
        return await client.SendCancelableAsync(request, requestCancellation, operation.Token);
    }

    private static async Task<int> ListSessionsAsync(
        EditorCliOptions options,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken
    ) {
        IReadOnlyList<EditorAutomationSession> sessions = EditorAutomationSessions.Discover(options.discovery);
        // Probes run concurrently so stale endpoint records cost one probe timeout in total.
        Task<(EditorAutomationResponse? response, string? failure)>[] probes = sessions
            .Select(session => ProbeSessionAsync(session, cancellationToken))
            .ToArray();
        await Task.WhenAll(probes);
        for (int index = 0; index < sessions.Count; index++)
        {
            (EditorAutomationResponse? response, string? failure) = probes[index].Result;
            if (response is not null)
            {
                await WriteAsync(output, response);
            }
            else
            {
                await error.WriteLineAsync($"Session {sessions[index].sessionID:D} is unavailable: {failure}");
            }
        }
        return 0;
    }

    private static async Task<(EditorAutomationResponse? response, string? failure)> ProbeSessionAsync(
        EditorAutomationSession session,
        CancellationToken cancellationToken
    ) {
        if (!IsProcessRunning(session.processID))
        {
            return (null, $"Editor process {session.processID} is not running.");
        }
        using CancellationTokenSource probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        probe.CancelAfter(TimeSpan.FromSeconds(3));
        string phase = "ConnectAsync";
        try
        {
            using EditorAutomationClient client = await EditorAutomationClient.ConnectAsync(session, probe.Token);
            phase = "probe hello";
            EditorAutomationResponse response = await client.SendAsync(new EditorAutomationRequest
            {
                requestID = Guid.NewGuid(),
                sessionID = session.sessionID,
                operation = "hello"
            }, probe.Token);
            return (response, null);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException
                                          || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (null, $"{phase}: {exception.Message}");
        }
    }

    private static bool IsProcessRunning(int processID)
    {
        try
        {
            using Process process = Process.GetProcessById(processID);
            return !process.HasExited;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return false;
        }
    }

    private static EditorAutomationRequest ReadFile(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is <= 0 or > EditorAutomationProtocol.C_MAX_MESSAGE_BYTES)
        {
            throw new ArgumentException("The request file exceeds the protocol size limit or is empty.");
        }
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return EditorAutomationProtocol.ReadRequest(bytes);
    }

    private static async Task WriteAsync(
        TextWriter output,
        EditorAutomationResponse response
    ) {
        await output.WriteLineAsync(Encoding.UTF8.GetString(EditorAutomationProtocol.WriteResponse(response)));
        await output.FlushAsync();
    }
}
