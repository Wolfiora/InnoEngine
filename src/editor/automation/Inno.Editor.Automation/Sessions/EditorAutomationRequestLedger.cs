using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationRequestLedger(
    Guid sessionID,
    int maximumRequests,
    int maximumResponseBytes
) {
    private readonly Lock m_gate = new();
    private readonly Dictionary<Guid, Entry> m_seen = [];
    private readonly Dictionary<Guid, byte[]> m_responses = [];
    private readonly Queue<Guid> m_responseOrder = [];
    private readonly EditorAutomationArtifactStore m_artifacts = new();
    private long m_responseBytes;

    internal EditorAutomationResponse? Admit(
        EditorAutomationRequest request,
        Guid connectionID,
        Func<bool> enqueue
    ) {
        byte[] digest = SHA256.HashData(EditorAutomationProtocol.WriteRequest(request));
        lock (m_gate)
        {
            if (m_seen.TryGetValue(request.requestID, out Entry? previous))
            {
                return previous.digest.AsSpan().SequenceEqual(digest)
                       ? LookupCore(request.requestID, request.requestID, connectionID)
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
            if (!enqueue())
            {
                return Failure(request.requestID, "Unavailable", "The Editor request queue is full; no operation was executed.");
            }
            m_seen.Add(request.requestID, new Entry(digest));
            return null;
        }
    }

    internal void Start(Guid requestID)
    {
        lock (m_gate)
        {
            m_seen[requestID].state = RequestState.Running;
        }
    }

    internal void Defer(Guid requestID)
    {
        lock (m_gate)
        {
            m_seen[requestID].state = RequestState.Deferred;
        }
    }

    internal EditorAutomationResponse Complete(
        EditorAutomationResponse response,
        Guid? connectionID
    ) {
        lock (m_gate)
        {
            if (response.status == "Running")
            {
                response = Failure(
                    response.requestID,
                    "Indeterminate",
                    "The admitted request returned without a final outcome. Query current state before taking further action."
                );
            }
            EditorAutomationResponse result = Retain(response, connectionID);
            m_seen[response.requestID].state = response.status switch
            {
                "Succeeded" => RequestState.Succeeded,
                "Canceled" => RequestState.Canceled,
                "Indeterminate" => RequestState.Indeterminate,
                _ => RequestState.Failed
            };
            return result;
        }
    }

    internal void ExpireArtifacts()
    {
        lock (m_gate)
        {
            m_artifacts.Expire();
        }
    }

    internal void Disconnect(Guid connectionID)
    {
        lock (m_gate)
        {
            m_artifacts.Disconnect(connectionID);
        }
    }

    internal EditorAutomationResponse Lookup(
        Guid requested,
        Guid replyID,
        Guid connectionID
    ) {
        lock (m_gate)
        {
            return LookupCore(requested, replyID, connectionID);
        }
    }

    private EditorAutomationResponse Retain(
        EditorAutomationResponse response,
        Guid? connectionID
    ) {
        EditorAutomationArtifact? artifact = response.artifact;
        string? retainedBase64 = null;
        EditorAutomationResponse retainedResponse = response;
        if (artifact is not null)
        {
            EditorAutomationArtifactDisposition disposition;
            if (artifact.disposition is EditorAutomationArtifactDisposition.Omitted omitted)
            {
                disposition = omitted;
            }
            else
            {
                bool replyFits = false;
                if (artifact.base64 is string payload)
                {
                    byte[] inlineResponse = EditorAutomationProtocol.WriteResponse(
                        response with
                        {
                            artifact = artifact with
                            {
                                base64 = null,
                                disposition = new EditorAutomationArtifactDisposition.InlineAvailable()
                            }
                        }
                    );
                    replyFits = FitsReply(
                        payload,
                        EditorAutomationProtocol.C_MAX_MESSAGE_BYTES - inlineResponse.Length
                    );
                }
                disposition = m_artifacts.Retain(
                    response.requestID,
                    connectionID,
                    artifact.base64,
                    artifact.byteCount,
                    replyFits,
                    out retainedBase64
                );
            }
            retainedResponse = response with
            {
                artifact = artifact with { base64 = retainedBase64, disposition = disposition }
            };
        }
        EditorAutomationArtifact? retainedArtifact = retainedResponse.artifact;
        byte[] bytes = EditorAutomationProtocol.WriteResponse(
            retainedArtifact is null
            ? retainedResponse
            : retainedResponse with { artifact = retainedArtifact with { base64 = null } }
        );
        while (m_responseOrder.Count > 0 && m_responseBytes + bytes.Length > maximumResponseBytes)
        {
            Guid oldest = m_responseOrder.Dequeue();
            if (m_responses.Remove(oldest, out byte[]? removed))
            {
                m_responseBytes -= removed.Length;
                m_artifacts.Remove(oldest);
            }
        }
        if (bytes.Length > maximumResponseBytes)
        {
            if (retainedBase64 is not null && retainedArtifact is not null)
            {
                m_artifacts.Remove(response.requestID);
                retainedResponse = retainedResponse with
                {
                    artifact = retainedArtifact with
                    {
                        base64 = null,
                        disposition = new EditorAutomationArtifactDisposition.Omitted(
                            EditorAutomationArtifactOmissionReason.QuotaExhausted
                        )
                    }
                };
            }
            return retainedResponse.artifact is EditorAutomationArtifact unretainedArtifact
                   ? retainedResponse with { artifact = unretainedArtifact with { base64 = null } }
                   : retainedResponse;
        }
        m_responses.Add(response.requestID, bytes);
        m_responseOrder.Enqueue(response.requestID);
        m_responseBytes += bytes.Length;
        return retainedResponse;
    }

    private EditorAutomationResponse LookupCore(
        Guid requested,
        Guid replyID,
        Guid connectionID
    ) {
        if (!m_seen.TryGetValue(requested, out Entry? entry))
        {
            return Failure(replyID, "NotFound", "This session has not admitted that request.");
        }
        if (entry.state is RequestState.Queued or RequestState.Running or RequestState.Deferred)
        {
            return Failure(replyID, "Running", "The request has not produced an outcome yet.") with
            {
                data = EditorAutomationProtocol.Capture(
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["requestState"] = entry.state.ToString() }
                )
            };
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
        EditorAutomationArtifact? artifact = result.artifact;
        if (artifact is not null)
        {
            if (artifact.disposition is EditorAutomationArtifactDisposition.InlineAvailable)
            {
                EditorAutomationArtifactDisposition disposition = m_artifacts.Read(
                    requested,
                    connectionID,
                    out string? base64
                );
                artifact = artifact with { base64 = base64, disposition = disposition };
            }
            else if (artifact.disposition is EditorAutomationArtifactDisposition.Omitted)
            {
                artifact = artifact with { base64 = null };
            }
            else
            {
                artifact = artifact with
                {
                    base64 = null,
                    disposition = new EditorAutomationArtifactDisposition.Omitted(
                        EditorAutomationArtifactOmissionReason.ReadFailure
                    )
                };
            }
        }
        return new EditorAutomationResponse
        {
            requestID = replyID,
            sessionID = sessionID,
            status = result.status,
            message = result.message,
            data = result.data,
            artifact = artifact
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

    private static bool FitsReply(
        string base64,
        int remaining
    ) => base64.Length <= remaining / 6
         || (base64.Length <= remaining && JsonEncodedText.Encode(base64).EncodedUtf8Bytes.Length <= remaining);

    private enum RequestState
    {
        Queued,
        Running,
        Deferred,
        Succeeded,
        Failed,
        Canceled,
        Indeterminate
    }

    private sealed class Entry(byte[] digest)
    {
        internal byte[] digest { get; } = digest;
        internal RequestState state { get; set; }
    }
}
