using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

using Request = Inno.Editor.Automation.EditorAutomationRequest;

namespace Inno.Editor.Automation;

public static partial class EditorCliApplication
{
    private const string C_MCP_PROTOCOL_VERSION = "2025-06-18";

    private const string C_MCP_INSTRUCTIONS = "Each tool is one Editor automation operation. "
                                              + "Call actions and queries first, choose actions by their description and contracts, "
                                              + "execute them, save explicitly and verify by querying again. "
                                              + "Never edit engine asset files directly.";

    private static readonly JsonSerializerOptions MCP_OUTPUT = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static async Task<int> ServeMcpAsync(
        EditorCliMessageReader reader,
        EditorAutomationClient client,
        TimeSpan timeout,
        TextWriter output,
        CancellationToken cancellationToken
    ) {
        using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bool initializing = false;
        bool initialized = false;
        Task<string?> next = reader.ReadAsync(lifetime.Token);
        Task<JsonObject>? active = null;
        JsonNode? activeID = null;
        CancellationTokenSource? request = null;
        try
        {
            while (true)
            {
                if (active is not null)
                {
                    await Task.WhenAny(active, next);
                    if (active.IsCompleted)
                    {
                        JsonObject result = await active;
                        if (!request!.IsCancellationRequested)
                        {
                            await WriteMcpAsync(output, McpResult(activeID!, result));
                        }
                        active = null;
                        activeID = null;
                        request.Dispose();
                        request = null;
                        continue;
                    }
                }
                string? line = await next;
                if (line is null)
                {
                    if (active is not null)
                    {
                        await active;
                        continue;
                    }
                    return 0;
                }
                next = reader.ReadAsync(lifetime.Token);
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }
                JsonObject? message;
                try
                {
                    message = JsonNode.Parse(line) as JsonObject;
                }
                catch (JsonException)
                {
                    await WriteMcpAsync(output, McpError(null, -32_700, "The message is not valid JSON."));
                    continue;
                }
                JsonNode? id = message?["id"]?.DeepClone();
                if (message is null || !JsonNode.DeepEquals(message["jsonrpc"], JsonValue.Create("2.0"))
                    || message["method"] is not JsonValue methodValue || !methodValue.TryGetValue(out string? method)
                    || (message.ContainsKey("id") && !IsMcpRequestID(id))
                    || (message.ContainsKey("params") && message["params"] is not JsonObject)
                ) {
                    await WriteMcpAsync(output, McpError(null, -32_600, "The message is not a supported JSON-RPC request."));
                    continue;
                }
                JsonObject parameters = message["params"] as JsonObject ?? [];
                if (id is null)
                {
                    if (method == "notifications/initialized" && initializing)
                    {
                        initialized = true;
                    }
                    else if (method == "notifications/cancelled" && activeID is not null
                             && JsonNode.DeepEquals(parameters["requestId"], activeID)
                    ) {
                        request!.Cancel();
                    }
                    continue;
                }
                if (method == "tools/call" && initialized && active is null)
                {
                    activeID = id;
                    request = new CancellationTokenSource();
                    active = CallMcpToolAsync(parameters, id, client, timeout, request, lifetime.Token);
                    continue;
                }
                bool validInitialize = method == "initialize" && !initializing
                                       && parameters["protocolVersion"] is JsonValue version
                                       && version.TryGetValue(out string? requestedVersion)
                                       && DateOnly.TryParseExact(
                                           requestedVersion,
                                           "yyyy-MM-dd",
                                           CultureInfo.InvariantCulture,
                                           DateTimeStyles.None,
                                           out _
                                       );
                initializing |= validInitialize;
                JsonObject reply = method switch
                {
                    "initialize" when validInitialize => McpResult(id, new JsonObject
                    {
                        ["protocolVersion"] = C_MCP_PROTOCOL_VERSION,
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "inno-editor", ["version"] = "1" },
                        ["instructions"] = C_MCP_INSTRUCTIONS
                    }),
                    "initialize" => McpError(id, -32_602, "Expected an initial initialize request with a protocolVersion."),
                    "ping" => McpResult(id, []),
                    "tools/list" or "tools/call" when !initialized => McpError(id, -32_000, "The MCP session is not initialized."),
                    "tools/list" => McpResult(id, new JsonObject { ["tools"] = McpToolList() }),
                    "tools/call" => McpError(id, -32_000, "This connection already has an active tool call; no work was started."),
                    _ => McpError(id, -32_601, $"The method '{method}' is not supported.")
                };
                await WriteMcpAsync(output, reply);
            }
        }
        finally
        {
            lifetime.Cancel();
            try
            {
                if (active is not null)
                {
                    _ = await active;
                }
            }
            catch (Exception failure) when (failure is IOException or OperationCanceledException or ObjectDisposedException) {}
            finally
            {
                request?.Dispose();
            }
        }
    }

    private static bool IsMcpRequestID(JsonNode? id)
        => id is JsonValue value && (value.TryGetValue<string>(out _) || value.TryGetValue<long>(out _));

    private static JsonArray McpToolList()
    {
        var tools = new JsonArray();
        foreach (EditorAutomationOperationDescriptor operation in EditorAutomationOperations.all)
        {
            string[] requiredProperties = operation.required is { } required ? [required] : [];
            tools.Add(new JsonObject
            {
                ["name"] = operation.name,
                ["description"] = operation.description,
                ["inputSchema"] = McpObjectSchema(
                    [.. operation.properties, nameof(Request.requestID)],
                    requiredProperties
                )
            });
        }
        return tools;
    }

    private static JsonObject McpObjectSchema(
        string[] properties,
        string[] required
    ) {
        var schema = new JsonObject();
        foreach (string property in properties)
        {
            schema[property] = property == nameof(Request.steps)
                               ? McpBatchStepsSchema()
                               : EditorAutomationProtocol.DescribeRequestProperty(property);
        }
        var result = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = schema,
            ["additionalProperties"] = false
        };
        if (required.Length > 0)
        {
            var names = new JsonArray();
            foreach (string name in required)
            {
                names.Add(name);
            }
            result["required"] = names;
        }
        return result;
    }

    private static JsonObject McpBatchStepsSchema()
    {
        EditorAutomationOperationDescriptor execute = EditorAutomationOperations.execute;
        JsonObject step = McpObjectSchema(
            [.. execute.batchProperties!, nameof(Request.operation), nameof(Request.name)],
            [nameof(Request.operation), nameof(Request.name), execute.required!]
        );
        step["properties"]![nameof(Request.operation)]!["const"] = execute.name;
        return new JsonObject { ["type"] = "array", ["items"] = step };
    }

    private static async Task<JsonObject> CallMcpToolAsync(
        JsonObject parameters,
        JsonNode id,
        EditorAutomationClient client,
        TimeSpan timeout,
        CancellationTokenSource requestCancellation,
        CancellationToken cancellationToken
    ) {
        string name = parameters["name"] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;
        EditorAutomationOperationDescriptor? tool = EditorAutomationOperations.Find(name);
        if (tool is null)
        {
            return McpToolResult($"The tool '{name}' is unknown.", true);
        }
        if (parameters.ContainsKey("arguments") && parameters["arguments"] is not JsonObject)
        {
            return McpToolResult("Tool arguments must be an object.", true);
        }
        JsonObject arguments = parameters["arguments"]?.DeepClone() as JsonObject ?? [];
        foreach ((string argument, _) in arguments)
        {
            if (argument != nameof(Request.requestID)
                && !tool.properties.Contains(argument, StringComparer.Ordinal)
            ) {
                return McpToolResult($"The tool '{name}' does not accept '{argument}'.", true);
            }
        }
        if (tool.required is not null && arguments[tool.required] is null)
        {
            return McpToolResult($"The tool '{name}' requires '{tool.required}'.", true);
        }
        arguments["operation"] = tool.name;
        EditorAutomationRequest request;
        try
        {
            request = EditorAutomationProtocol.ReadRequest(Encoding.UTF8.GetBytes(arguments.ToJsonString()));
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException or InvalidDataException)
        {
            return McpToolResult(exception.Message, true);
        }
        EditorAutomationResponse response;
        try
        {
            response = await ExchangeAsync(request, client, timeout, requestCancellation, cancellationToken);
        }
        catch (OperationCanceledException) when (requestCancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return McpToolResult("The tool call was canceled.", true);
        }
        EditorAutomationArtifact? artifact = response.artifact;
        if (artifact is not null)
        {
            if (artifact.disposition is EditorAutomationArtifactDisposition.InlineAvailable
                && !artifact.mediaType.StartsWith("image/", StringComparison.Ordinal)
            ) {
                artifact = artifact with
                {
                    base64 = null,
                    disposition = new EditorAutomationArtifactDisposition.Omitted(
                        EditorAutomationArtifactOmissionReason.UnsupportedFormat
                    )
                };
            }
            else if (artifact.disposition is EditorAutomationArtifactDisposition.Omitted)
            {
                artifact = artifact with { base64 = null };
            }
        }
        EditorAutomationResponse textResponse = artifact is null
                                                ? response
                                                : response with { artifact = artifact with { base64 = null } };
        JsonObject result = McpToolResult(
            Encoding.UTF8.GetString(EditorAutomationProtocol.WriteResponse(textResponse)),
            response.status is not "Succeeded" and not "Running"
        );
        if (artifact is not null)
        {
            JsonArray contents = (JsonArray)result["content"]!;
            JsonObject content = artifact.disposition switch
            {
                EditorAutomationArtifactDisposition.InlineAvailable when artifact.base64 is not null
                    => new JsonObject { ["type"] = "image", ["data"] = string.Empty, ["mimeType"] = artifact.mediaType },
                EditorAutomationArtifactDisposition.Omitted omitted
                    => new JsonObject { ["type"] = "text", ["text"] = ArtifactOmissionMessage(omitted.reason) },
                _ => new JsonObject { ["type"] = "text", ["text"] = "The artifact is not available inline." }
            };
            contents.Add(content);
            if (content.ContainsKey("data") && artifact.base64 is string bytes)
            {
                JsonObject envelope = McpResult(id.DeepClone(), result);
                int overhead = Encoding.UTF8.GetByteCount(envelope.ToJsonString(MCP_OUTPUT));
                envelope.Remove("result");
                if (bytes.Length <= EditorAutomationProtocol.C_MAX_INLINE_RESPONSE_BYTES - overhead)
                {
                    content["data"] = bytes;
                }
                else
                {
                    const EditorAutomationArtifactOmissionReason C_REASON = EditorAutomationArtifactOmissionReason.QuotaExhausted;
                    contents[0]!["text"] = Encoding.UTF8.GetString(
                        EditorAutomationProtocol.WriteResponse(
                            textResponse with
                            {
                                artifact = EditorAutomationProtocol.Omit(artifact, C_REASON)
                            }
                        )
                    );
                    contents[1] = new JsonObject { ["type"] = "text", ["text"] = ArtifactOmissionMessage(C_REASON) };
                }
            }
        }
        return result;
    }

    private static string ArtifactOmissionMessage(EditorAutomationArtifactOmissionReason reason)
        => reason switch
    {
        EditorAutomationArtifactOmissionReason.QuotaExhausted
            => "The artifact was omitted because the inline quota was exhausted.",
        EditorAutomationArtifactOmissionReason.Expired => "The artifact's inline bytes have expired.",
        EditorAutomationArtifactOmissionReason.UnsupportedFormat => "The artifact format is not supported inline.",
        EditorAutomationArtifactOmissionReason.ReadFailure => "The artifact bytes could not be read.",
        _ => "The artifact is not available inline."
    };

    private static JsonObject McpToolResult(
        string text,
        bool isError
    ) => new()
    {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["isError"] = isError
    };

    private static JsonObject McpResult(
        JsonNode id,
        JsonObject result
    ) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    };

    private static JsonObject McpError(
        JsonNode? id,
        int code,
        string message
    ) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    };

    private static async Task WriteMcpAsync(
        TextWriter output,
        JsonObject message
    ) {
        await output.WriteLineAsync(message.ToJsonString(MCP_OUTPUT));
        await output.FlushAsync();
    }
}
