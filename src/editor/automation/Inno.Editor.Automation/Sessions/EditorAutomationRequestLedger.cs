using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationRequestLedger(
    Guid sessionID,
    int maximumRequests,
    int maximumResponseBytes
) {
    private readonly Dictionary<Guid, byte[]> m_seen = [];
    private readonly Dictionary<Guid, byte[]> m_responses = [];
    private readonly Queue<Guid> m_responseOrder = [];
    private readonly HashSet<Guid> m_running = [];
    private long m_responseBytes;

    internal EditorAutomationResponse? Admit(EditorAutomationRequest request)
    {
        byte[] digest = SHA256.HashData(EditorAutomationProtocol.WriteRequest(request));
        if (m_seen.TryGetValue(request.requestID, out byte[]? previous))
        {
            return previous.AsSpan().SequenceEqual(digest)
                   ? Lookup(request.requestID, request.requestID)
                   : Failure(request.requestID, "Conflict", "This request identity already describes a different operation.");
        }
        if (m_seen.Count >= maximumRequests)
        {
            return Failure(
                request.requestID,
                "Unavailable",
                "This session's request identity capacity is exhausted; no operation was executed."
            );
        }
        m_seen.Add(request.requestID, digest);
        return null;
    }

    internal void Defer(Guid requestID) => m_running.Add(requestID);

    internal void Complete(EditorAutomationResponse response)
    {
        m_running.Remove(response.requestID);
        byte[] bytes = EditorAutomationProtocol.WriteResponse(response);
        while (m_responseOrder.Count > 0 && m_responseBytes + bytes.Length > maximumResponseBytes)
        {
            Guid oldest = m_responseOrder.Dequeue();
            if (m_responses.Remove(oldest, out byte[]? removed))
            {
                m_responseBytes -= removed.Length;
            }
        }
        if (bytes.Length <= maximumResponseBytes)
        {
            m_responses.Add(response.requestID, bytes);
            m_responseOrder.Enqueue(response.requestID);
            m_responseBytes += bytes.Length;
        }
    }

    internal EditorAutomationResponse Lookup(
        Guid requested,
        Guid replyID
    ) {
        if (!m_seen.ContainsKey(requested))
        {
            return Failure(replyID, "NotFound", "This session has not admitted that request.");
        }
        if (m_running.Contains(requested))
        {
            return Failure(
                replyID,
                "Running",
                "The request is still running; its response is delivered to the connection that sent it."
            );
        }
        if (!m_responses.TryGetValue(requested, out byte[]? bytes))
        {
            return Failure(
                replyID,
                "Indeterminate",
                "The request was admitted but its outcome is no longer retained. "
                + "Query current state; do not repeat it with a new identity."
            );
        }
        EditorAutomationResponse result = EditorAutomationProtocol.ReadResponse(bytes);
        return new EditorAutomationResponse
        {
            requestID = replyID,
            sessionID = sessionID,
            status = result.status,
            message = result.message,
            data = result.data
        };
    }

    private EditorAutomationResponse Failure(
        Guid requestID,
        string status,
        string message
    ) => new()
    {
        requestID = requestID,
        sessionID = sessionID,
        status = status,
        message = message
    };
}
