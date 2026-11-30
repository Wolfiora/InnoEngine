using System;
using System.Globalization;
using System.IO;
using System.Text;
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

    private static readonly string[] EXECUTE_PROPERTIES =
    [
        nameof(Request.action),
        nameof(Request.arguments),
        nameof(Request.argumentContract),
        nameof(Request.targets),
        nameof(Request.area),
        nameof(Request.expectedGeneration)
    ];

    private static readonly (string name, string description, string[] properties, string? required)[] MCP_TOOLS =
    [
        ("actions", "Lists every Editor action with its description, contracts, source and catalog generation.", [], null),
        ("describe", "Describes one Editor action, including its argument parameter contracts.", [nameof(
            Request.action
        )], nameof(Request.action)),
        ("queries", "Lists Editor queries, or describes one query when query is set.", [nameof(Request.query)], null),
        (
            "query",
            "Captures one Editor query snapshot for optional stable target references.",
            [nameof(Request.query), nameof(Request.arguments), nameof(Request.targets), nameof(Request.offset), nameof(Request.count)],
            nameof(Request.query)
        ),
        (
            "execute",
            "Executes one Editor action with stable target references and serialized arguments.",
            [.. EXECUTE_PROPERTIES, nameof(Request.operationID)],
            nameof(Request.action)
        ),
        ("begin", "Begins a named continuous edit owned by this client.", [nameof(Request.name)], nameof(Request.name)),
        ("commit", "Commits a continuous edit as one History entry.", [nameof(Request.operationID)], nameof(Request.operationID)),
        ("cancel", "Cancels a continuous edit and rolls back its changes.", [nameof(Request.operationID)], nameof(Request.operationID)),
        ("operation", "Reads the state of a continuous edit.", [nameof(Request.operationID)], nameof(Request.operationID)),
        (
            "batch",
            "Runs uniquely named transactional execute steps in order as one Undo entry.",
            [nameof(Request.name), nameof(Request.steps)],
            nameof(Request.steps)
        ),
        (
            "events",
            "Reads completed actions and Play Mode state changes recorded after a journal cursor; pass nextCursor to the next call.",
            [nameof(Request.after), nameof(Request.kinds), nameof(Request.count)],
            null
        ),
        (
            "result",
            "Reads the retained outcome of a request without executing it again.",
            [nameof(Request.resultRequestID)],
            nameof(Request.resultRequestID)
        )
    ];

    private static async Task<int> ServeMcpAsync(
        EditorCliMessageReader reader,
        EditorAutomationClient client,
        IEditorCliSession? host,
        TimeSpan timeout,
        TextWriter output,
        CancellationTokenSource lifetime
    ) {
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
                string? line = await PumpUntilAsync(next, host, lifetime);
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
                    active = CallMcpToolAsync(parameters, client, host, timeout, request, lifetime.Token);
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
        foreach ((string name, string description, string[] properties, string? required) in MCP_TOOLS)
        {
            tools.Add(new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = McpObjectSchema(
                    [.. properties, nameof(Request.requestID)],
                    required is null ? [] : [required]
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
        JsonObject step = McpObjectSchema(
            [.. EXECUTE_PROPERTIES, nameof(Request.operation), nameof(Request.name)],
            [nameof(Request.operation), nameof(Request.name), nameof(Request.action)]
        );
        step["properties"]![nameof(Request.operation)]!["const"] = "execute";
        return new JsonObject { ["type"] = "array", ["items"] = step };
    }

    private static async Task<JsonObject> CallMcpToolAsync(
        JsonObject parameters,
        EditorAutomationClient client,
        IEditorCliSession? host,
        TimeSpan timeout,
        CancellationTokenSource requestCancellation,
        CancellationToken cancellationToken
    ) {
        string name = parameters["name"] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;
        int toolIndex = Array.FindIndex(MCP_TOOLS, tool => tool.name == name);
        if (toolIndex < 0)
        {
            return McpToolResult($"The tool '{name}' is unknown.", true);
        }
        if (parameters.ContainsKey("arguments") && parameters["arguments"] is not JsonObject)
        {
            return McpToolResult("Tool arguments must be an object.", true);
        }
        JsonObject arguments = parameters["arguments"]?.DeepClone() as JsonObject ?? [];
        (_, _, string[] properties, string? required) = MCP_TOOLS[toolIndex];
        foreach ((string argument, _) in arguments)
        {
            if (argument != nameof(Request.requestID) && !Array.Exists(properties, property => property == argument))
            {
                return McpToolResult($"The tool '{name}' does not accept '{argument}'.", true);
            }
        }
        if (required is not null && arguments[required] is null)
        {
            return McpToolResult($"The tool '{name}' requires '{required}'.", true);
        }
        arguments["operation"] = name;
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
            response = await ExchangeAsync(request, client, host, timeout, requestCancellation, cancellationToken);
        }
        catch (OperationCanceledException) when (requestCancellation.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return McpToolResult("The tool call was canceled.", true);
        }
        EditorAutomationArtifact? artifact = response.artifact;
        EditorAutomationResponse textResponse = artifact is null
                                                ? response
                                                : response with { artifact = artifact with { base64 = null } };
        JsonObject result = McpToolResult(
            Encoding.UTF8.GetString(EditorAutomationProtocol.WriteResponse(textResponse)),
            response.status is not "Succeeded" and not "Running"
        );
        if (artifact is not null)
        {
            JsonObject content = artifact.base64 is string bytes && artifact.mediaType.StartsWith("image/", StringComparison.Ordinal)
                                 ? new JsonObject { ["type"] = "image", ["data"] = bytes, ["mimeType"] = artifact.mediaType }
                                 : new JsonObject { ["type"] = "text", ["text"] = "The artifact was produced but is not inline." };
            ((JsonArray)result["content"]!).Add(content);
        }
        return result;
    }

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
        await output.WriteLineAsync(message.ToJsonString());
        await output.FlushAsync();
    }
}
