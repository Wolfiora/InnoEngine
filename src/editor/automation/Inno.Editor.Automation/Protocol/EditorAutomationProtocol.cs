using System;
using System.Buffers;
using System.Buffers.Text;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation;

/// <summary>
/// Copies bounded protocol messages using generated neutral contracts without inspecting live engine objects.
/// </summary>
public sealed class EditorAutomationProtocol
{
    /// <summary>
    /// Gets the protocol version with session-bound targets and bounded artifact continuations.
    /// </summary>
    /// <remarks>
    /// An inline receipt on the pipe has a null base64 field. Raw continuation frames follow it in order before the
    /// next receipt. Each frame carries exactly 256 KiB except the last, which carries the remaining byte count.
    /// </remarks>
    public const int PROTOCOL_VERSION = 3;

    /// <summary>
    /// Maximum UTF-8 control message size, independent of artifact continuations.
    /// </summary>
    public const int MAX_MESSAGE_BYTES = 4_194_304;

    internal const int MAX_ARTIFACT_BYTES = 16 * 1024 * 1024;
    internal const int ARTIFACT_CHUNK_BYTES = 256 * 1024;
    internal const int MAX_INLINE_RESPONSE_BYTES = ((MAX_ARTIFACT_BYTES + 2) / 3 * 4) + ARTIFACT_CHUNK_BYTES;

    private readonly SearchValues<char> m_base64Alphabet = SearchValues.Create(
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/="
    );

    private readonly EditorAutomationJsonContext m_json = new(new JsonSerializerOptions
    {
        MaxDepth = 64,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true
    });

    private readonly JsonSerializerOptions m_queryResults;

    /// <summary>
    /// Creates an isolated serializer and query metadata cache for this protocol endpoint.
    /// </summary>
    public EditorAutomationProtocol()
    {
        m_queryResults = new(m_json.Options)
        {
            TypeInfoResolver = JsonTypeInfoResolver.Combine(m_json, new DefaultJsonTypeInfoResolver())
        };
    }

    /// <summary>
    /// Decodes an owned request without resolving targets or executing actions.
    /// </summary>
    /// <param name="utf8">
    /// Borrowed UTF-8 bytes within the protocol size limit.
    /// </param>
    /// <returns>
    /// Independently owned request values safe to queue to the Editor owner thread.
    /// </returns>
    /// <exception cref="JsonException">
    /// A field is unknown, duplicated, malformed or incompatible with the protocol declaration.
    /// </exception>
    public EditorAutomationRequest ReadRequest(ReadOnlySpan<byte> utf8)
    {
        ValidateLength(utf8.Length);
        return JsonSerializer.Deserialize(utf8, m_json.EditorAutomationRequest)
               ?? throw new JsonException("An automation request cannot be null.");
    }

    /// <summary>
    /// Encodes and bounds a request before it crosses a process or thread boundary.
    /// </summary>
    /// <param name="request">
    /// Borrowed request values; they must remain unchanged during encoding.
    /// </param>
    /// <returns>
    /// Caller-owned protocol bytes.
    /// </returns>
    public byte[] WriteRequest(EditorAutomationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        byte[] result = JsonSerializer.SerializeToUtf8Bytes(request, m_json.EditorAutomationRequest);
        ValidateLength(result.Length);
        return result;
    }

    /// <summary>
    /// Decodes a bounded control reply or a standalone response with an inline artifact.
    /// </summary>
    /// <param name="utf8">
    /// Borrowed UTF-8 protocol response bytes.
    /// </param>
    /// <returns>
    /// Owned result values, independently of the sending process.
    /// </returns>
    public EditorAutomationResponse ReadResponse(ReadOnlySpan<byte> utf8)
    {
        ValidateLength(utf8.Length, MAX_INLINE_RESPONSE_BYTES);
        EditorAutomationResponse response = JsonSerializer.Deserialize(utf8, m_json.EditorAutomationResponse)
                                            ?? throw new JsonException("An automation response cannot be null.");
        if (utf8.Length > MAX_MESSAGE_BYTES
            && (response.artifact is not { base64: string encoded } artifact || !IsInlineArtifact(artifact, encoded))
        ) {
            throw new JsonException("Only a bounded inline artifact can exceed the control message limit.");
        }
        return response;
    }

    /// <summary>
    /// Encodes a control reply or a standalone response with a separately bounded inline artifact.
    /// </summary>
    /// <param name="response">
    /// Borrowed immutable outcome values.
    /// </param>
    /// <returns>
    /// Caller-owned bounded protocol bytes.
    /// </returns>
    public byte[] WriteResponse(EditorAutomationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.artifact is { base64: string encoded } artifact && IsInlineArtifact(artifact, encoded))
        {
            byte[] receipt = SerializeResponse(response with { artifact = artifact with { base64 = null } });
            byte[] frame = CreateInlineFrame(receipt, encoded.Length, out int contentOffset);
            Encoding.ASCII.GetBytes(encoded.AsSpan(), frame.AsSpan(contentOffset, encoded.Length));
            return frame;
        }
        return SerializeResponse(response);
    }

    internal bool FitsInlineResponse(
        int receiptLength,
        int byteCount
    ) => byteCount is >= 0 and <= MAX_ARTIFACT_BYTES
         && receiptLength - "null"u8.Length + 2 + Base64.GetMaxEncodedToUtf8Length(byteCount) <= MAX_INLINE_RESPONSE_BYTES;

    internal EditorAutomationResponse ToInlineResponse(EditorAutomationReply reply)
    {
        if (reply.payload is not EditorActionArtifact payload || reply.receipt.artifact is not { } artifact)
        {
            return reply.receipt;
        }
        try
        {
            ReadOnlySpan<byte> bytes = payload.bytes;
            if (bytes.IsEmpty)
            {
                return reply.receipt with { artifact = Omit(artifact, EditorAutomationArtifactOmissionReason.ReadFailure) };
            }
            return FitsInlineResponse(WriteResponse(reply.receipt).Length, bytes.Length)
                   ? reply.receipt with { artifact = artifact with { base64 = Convert.ToBase64String(bytes) } }
                   : reply.receipt with { artifact = Omit(artifact, EditorAutomationArtifactOmissionReason.QuotaExhausted) };
        }
        finally
        {
            payload.DiscardBufferedBytes();
        }
    }

    internal EditorAutomationArtifact Omit(
        EditorAutomationArtifact artifact,
        EditorAutomationArtifactOmissionReason reason
    ) => artifact with
    {
        base64 = null,
        disposition = new EditorAutomationArtifactDisposition.Omitted(reason)
    };

    internal JsonElement CaptureQueryResult(
        object? value,
        Type type,
        Guid sessionID
    ) {
        var options = new JsonSerializerOptions(m_queryResults);
        options.Converters.Add(new EditorAutomationObjectReferenceJsonConverter(sessionID));
        return JsonSerializer.SerializeToElement(value, options.GetTypeInfo(type));
    }

    internal JsonElement Capture<T>(T value)
        => JsonSerializer.SerializeToElement(value, (JsonTypeInfo<T>)m_json.GetTypeInfo(typeof(T))!);

    internal JsonElement Capture<T>(
        T value,
        Guid sessionID
    ) {
        var options = new JsonSerializerOptions(m_queryResults);
        options.Converters.Add(new EditorAutomationObjectReferenceJsonConverter(sessionID));
        return JsonSerializer.SerializeToElement(value, typeof(T), options);
    }

    internal JsonNode DescribeRequestProperty(string name)
    {
        Type type = m_json.EditorAutomationRequest.Properties.Single(property => property.Name == name).PropertyType;
        if (type == typeof(JsonElement?))
        {
            return new JsonObject();
        }
        if (type == typeof(Guid))
        {
            return new JsonObject { ["type"] = "string", ["format"] = "uuid" };
        }
        return m_json.Options.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
    }

    private byte[] SerializeResponse(EditorAutomationResponse response)
    {
        byte[] result = JsonSerializer.SerializeToUtf8Bytes(response, m_json.EditorAutomationResponse);
        ValidateLength(result.Length);
        return result;
    }

    private bool IsInlineArtifact(
        EditorAutomationArtifact artifact,
        string encoded
    ) => artifact.disposition is EditorAutomationArtifactDisposition.InlineAvailable
         && artifact.byteCount is >= 0 and <= MAX_ARTIFACT_BYTES
         && encoded.Length == Base64.GetMaxEncodedToUtf8Length(artifact.byteCount)
         && !encoded.AsSpan().ContainsAnyExcept(m_base64Alphabet);

    private byte[] CreateInlineFrame(
        ReadOnlySpan<byte> receipt,
        int encodedLength,
        out int contentOffset
    ) {
        int frameLength = checked(receipt.Length - "null"u8.Length + 2 + encodedLength);
        ValidateLength(frameLength, MAX_INLINE_RESPONSE_BYTES);
        // Find the generated receipt's artifact slot, not a similarly named property in the action data.
        var reader = new Utf8JsonReader(receipt);
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("artifact"u8))
            {
                continue;
            }
            reader.Read();
            while (reader.Read() && reader.CurrentDepth == 2)
            {
                if (reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("base64"u8))
                {
                    reader.Read();
                    reader.Skip();
                    continue;
                }
                if (!reader.Read() || reader.TokenType != JsonTokenType.Null)
                {
                    break;
                }
                var frame = new byte[frameLength];
                int start = (int)reader.TokenStartIndex;
                int end = (int)reader.BytesConsumed;
                contentOffset = start + 1;
                receipt[..start].CopyTo(frame);
                frame[start] = (byte)'"';
                frame[contentOffset + encodedLength] = (byte)'"';
                receipt[end..].CopyTo(frame.AsSpan(contentOffset + encodedLength + 1));
                return frame;
            }
            break;
        }
        throw new JsonException("The artifact receipt has no empty inline slot.");
    }

    private void ValidateLength(
        int length,
        int maximum = MAX_MESSAGE_BYTES
    ) {
        if (length <= 0 || length > maximum)
        {
            throw new ArgumentOutOfRangeException(
                nameof(length),
                $"Automation responses and control messages require one through {maximum} UTF-8 bytes."
            );
        }
    }
}
