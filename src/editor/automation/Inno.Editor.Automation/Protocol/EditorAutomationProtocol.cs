using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Inno.Editor.Automation;

/// <summary>
/// Copies bounded protocol messages using generated neutral contracts without inspecting live engine objects.
/// </summary>
public static class EditorAutomationProtocol
{
    /// <summary>
    /// Gets the protocol version whose live target addresses carry their issuing session identity.
    /// </summary>
    public const int C_PROTOCOL_VERSION = 2;

    /// <summary>
    /// Maximum UTF-8 message size accepted by protocol version two.
    /// </summary>
    public const int C_MAX_MESSAGE_BYTES = 4_194_304;

    private static readonly EditorAutomationJsonContext JSON = new(new JsonSerializerOptions
    {
        MaxDepth = 64,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true
    });

    private static readonly JsonSerializerOptions QUERY_RESULTS = new(JSON.Options)
    {
        TypeInfoResolver = JsonTypeInfoResolver.Combine(JSON, new DefaultJsonTypeInfoResolver())
    };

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
    public static EditorAutomationRequest ReadRequest(ReadOnlySpan<byte> utf8)
    {
        ValidateLength(utf8.Length);
        return JsonSerializer.Deserialize(utf8, JSON.EditorAutomationRequest)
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
    public static byte[] WriteRequest(EditorAutomationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        byte[] result = JsonSerializer.SerializeToUtf8Bytes(request, JSON.EditorAutomationRequest);
        ValidateLength(result.Length);
        return result;
    }

    /// <summary>
    /// Decodes a bounded response without consulting a live Editor.
    /// </summary>
    /// <param name="utf8">
    /// Borrowed UTF-8 protocol response bytes.
    /// </param>
    /// <returns>
    /// Owned result values, independently of the sending process.
    /// </returns>
    public static EditorAutomationResponse ReadResponse(ReadOnlySpan<byte> utf8)
    {
        ValidateLength(utf8.Length);
        return JsonSerializer.Deserialize(utf8, JSON.EditorAutomationResponse)
               ?? throw new JsonException("An automation response cannot be null.");
    }

    /// <summary>
    /// Encodes a neutral response; oversized results must be queried in smaller pages.
    /// </summary>
    /// <param name="response">
    /// Borrowed immutable outcome values.
    /// </param>
    /// <returns>
    /// Caller-owned bounded protocol bytes.
    /// </returns>
    public static byte[] WriteResponse(EditorAutomationResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        byte[] result = JsonSerializer.SerializeToUtf8Bytes(response, JSON.EditorAutomationResponse);
        ValidateLength(result.Length);
        return result;
    }

    internal static JsonElement CaptureQueryResult(
        object? value,
        Type type,
        Guid sessionID
    ) {
        var options = new JsonSerializerOptions(QUERY_RESULTS);
        options.Converters.Add(new EditorAutomationObjectReferenceJsonConverter(sessionID));
        return JsonSerializer.SerializeToElement(value, options.GetTypeInfo(type));
    }

    internal static JsonElement Capture<T>(T value)
        => JsonSerializer.SerializeToElement(value, (JsonTypeInfo<T>)JSON.GetTypeInfo(typeof(T))!);

    internal static JsonElement Capture<T>(
        T value,
        Guid sessionID
    ) {
        var options = new JsonSerializerOptions(QUERY_RESULTS);
        options.Converters.Add(new EditorAutomationObjectReferenceJsonConverter(sessionID));
        return JsonSerializer.SerializeToElement(value, typeof(T), options);
    }

    internal static JsonNode DescribeRequestProperty(string name)
    {
        Type type = JSON.EditorAutomationRequest.Properties.Single(property => property.Name == name).PropertyType;
        if (type == typeof(JsonElement?))
        {
            return new JsonObject();
        }
        if (type == typeof(Guid))
        {
            return new JsonObject { ["type"] = "string", ["format"] = "uuid" };
        }
        return JSON.Options.GetJsonSchemaAsNode(type, new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });
    }

    private static void ValidateLength(int length)
    {
        if (length <= 0 || length > C_MAX_MESSAGE_BYTES)
        {
            throw new ArgumentOutOfRangeException(nameof(length), "Automation messages require one through 4,194,304 UTF-8 bytes.");
        }
    }
}
