using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

internal sealed class EditorAutomationRequestLedger(
    Guid sessionID,
    int maximumRequests,
    int maximumResponseBytes,
    TimeProvider artifactClock
) {
    private readonly EditorAutomationProtocol m_editorAutomationProtocol = new();
    private readonly Lock m_gate = new();
    private readonly Dictionary<Guid, Entry> m_seen = [];
    private readonly Dictionary<Guid, byte[]> m_responses = [];
    private readonly Queue<Guid> m_responseOrder = [];
    private readonly EditorAutomationArtifactStore m_artifacts = new(artifactClock);
    private long m_responseBytes;

    internal EditorAutomationResponse? Admit(
        EditorAutomationRequest request,
        Func<bool> enqueue
    ) {
        byte[] digest = SHA256.HashData(m_editorAutomationProtocol.WriteRequest(request));
        lock (m_gate)
        {
            if (m_seen.TryGetValue(request.requestID, out Entry? previous))
            {
                return previous.digest.AsSpan().SequenceEqual(digest)
                       ? LookupCore(request.requestID, request.requestID)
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
        EditorAutomationReply reply,
        Guid? connectionID
    ) {
        lock (m_gate)
        {
            EditorAutomationResponse response = reply.receipt;
            EditorActionArtifact? payload = reply.payload;
            if (response.status == "Running")
            {
                response = Failure(
                    response.requestID,
                    "Indeterminate",
                    "The admitted request returned without a final outcome. Query current state before taking further action."
                );
                payload = null;
            }
            EditorAutomationResponse result;
            try
            {
                result = Retain(response, payload, connectionID);
            }
            catch (Exception exception) when (exception is JsonException or ArgumentOutOfRangeException { ParamName: "length" })
            {
                result = Retain(
                    Failure(
                        response.requestID,
                        "Indeterminate",
                        "The admitted request returned a result that could not be encoded. Query current state before taking further action."
                    ),
                    null,
                    connectionID
                );
            }
            finally
            {
                reply.payload?.DiscardBufferedBytes();
            }
            m_seen[response.requestID].state = result.status switch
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

    internal byte[] WriteReply(
        EditorAutomationResponse receipt,
        Guid artifactRequestID,
        Guid connectionID,
        out ArtifactTransfer? artifactTransfer
    ) {
        artifactTransfer = null;
        if (receipt.artifact is not { disposition: EditorAutomationArtifactDisposition.InlineAvailable } artifact)
        {
            return m_editorAutomationProtocol.WriteResponse(receipt);
        }
        lock (m_gate)
        {
            EditorAutomationArtifactDisposition disposition = m_artifacts.ReserveTransfer(
                artifactRequestID,
                connectionID,
                out EditorAutomationArtifactStore.Artifact? transfer
            );
            if (transfer is not null)
            {
                try
                {
                    byte[] metadata = m_editorAutomationProtocol.WriteResponse(receipt);
                    artifactTransfer = new ArtifactTransfer(this, transfer);
                    return metadata;
                }
                catch
                {
                    m_artifacts.ReleaseTransfer(transfer);
                    throw;
                }
            }
            return m_editorAutomationProtocol.WriteResponse(
                receipt with { artifact = artifact with { disposition = disposition } }
            );
        }
    }

    internal EditorAutomationResponse Lookup(
        Guid requested,
        Guid replyID
    ) {
        lock (m_gate)
        {
            return LookupCore(requested, replyID);
        }
    }

    private void ReleaseTransfer(EditorAutomationArtifactStore.Artifact transfer)
    {
        lock (m_gate)
        {
            m_artifacts.ReleaseTransfer(transfer);
        }
    }

    private EditorAutomationResponse Retain(
        EditorAutomationResponse response,
        EditorActionArtifact? payload,
        Guid? connectionID
    ) {
        byte[] bytes = m_editorAutomationProtocol.WriteResponse(response);
        if (response.artifact is { } artifact && payload is not null)
        {
            EditorAutomationResponse quota = response with
            {
                artifact = EditorAutomationProtocol.Omit(artifact, EditorAutomationArtifactOmissionReason.QuotaExhausted)
            };
            // A replay can lose its transfer slot or its bytes, so the longest pipe omission must also fit.
            byte[] omissionBytes = m_editorAutomationProtocol.WriteResponse(quota);
            if (bytes.Length > maximumResponseBytes
                || !EditorAutomationProtocol.FitsInlineResponse(bytes.Length, payload.byteCount)
            ) {
                response = quota;
                bytes = omissionBytes;
            }
            else if (m_artifacts.Retain(response.requestID, connectionID, payload) is EditorAutomationArtifactDisposition.Omitted omitted)
            {
                response = quota;
                bytes = omissionBytes;
                if (omitted.reason != EditorAutomationArtifactOmissionReason.QuotaExhausted)
                {
                    response = response with { artifact = EditorAutomationProtocol.Omit(artifact, omitted.reason) };
                    bytes = m_editorAutomationProtocol.WriteResponse(response);
                }
            }
        }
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
            return response;
        }
        m_responses.Add(response.requestID, bytes);
        m_responseOrder.Enqueue(response.requestID);
        m_responseBytes += bytes.Length;
        return response;
    }

    private EditorAutomationResponse LookupCore(
        Guid requested,
        Guid replyID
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
        return m_editorAutomationProtocol.ReadResponse(bytes) with { requestID = replyID };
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

    internal sealed class ArtifactTransfer(
        EditorAutomationRequestLedger owner,
        EditorAutomationArtifactStore.Artifact transfer
    ) : IDisposable
    {
        private EditorAutomationArtifactStore.Artifact? m_transfer = transfer;

        /// <inheritdoc/>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref m_transfer, null) is { } released)
            {
                owner.ReleaseTransfer(released);
            }
        }

        internal TimeSpan remainingLifetime => artifact.remainingLifetime;
        internal EditorActionArtifact payload => artifact.payload;

        private EditorAutomationArtifactStore.Artifact artifact
            => m_transfer ?? throw new ObjectDisposedException(nameof(ArtifactTransfer));
    }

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
