using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Inno.Editor.Automation;
using Inno.Editor.PlayMode;

namespace Inno.Editor.Hosting;

public static partial class EditorCliApplication
{
    private const string C_MCP_PROTOCOL_VERSION = "2025-06-18";
    private const int C_MAX_MCP_IMAGE_BYTES = 16 * 1024 * 1024;

    private const string C_MCP_INSTRUCTIONS = "Each tool is one Editor automation operation. "
                                              + "Call actions and queries first, choose actions by their description and contracts, "
                                              + "execute them, save explicitly and verify by querying again. "
                                              + "Never edit engine asset files directly.";

    private static readonly (string name, string description, string schema)[] MCP_TOOLS =
    [
        ("actions", "Lists every Editor action with its description, contracts, source and catalog generation.", "{}"),
        ("describe", "Describes one Editor action, including its argument parameter contracts.", """{"action":{"type":"string"}}|action"""),
        ("queries", "Lists Editor queries, or describes one query when query is set.", """{"query":{"type":"string"}}"""),
        (
            "query",
            "Captures one Editor query snapshot for optional stable target references.",
            """{"query":{"type":"string"},"arguments":{},"targets":{"type":"array","items":{"type":"object"}},"offset":{"type":"integer"},"count":{"type":"integer"}}|query"""
        ),
        (
            "execute",
            "Executes one Editor action with stable target references and serialized arguments.",
            """{"action":{"type":"string"},"arguments":{},"argumentContract":{"type":"string"},"targets":{"type":"array","items":{"type":"object"}},"area":{"type":"string"},"expectedGeneration":{"type":"string"},"operationID":{"type":"string"}}|action"""
        ),
        ("begin", "Begins a named continuous edit owned by this client.", """{"name":{"type":"string"}}|name"""),
        ("commit", "Commits a continuous edit as one History entry.", """{"operationID":{"type":"string"}}|operationID"""),
        ("cancel", "Cancels a continuous edit and rolls back its changes.", """{"operationID":{"type":"string"}}|operationID"""),
        ("operation", "Reads the state of a continuous edit.", """{"operationID":{"type":"string"}}|operationID"""),
        (
            "batch",
            "Runs uniquely named transactional execute steps in order as one Undo entry.",
            """{"name":{"type":"string"},"steps":{"type":"array","items":{"type":"object"}}}|steps"""
        ),
        (
            "events",
            "Reads completed actions and Play Mode state changes recorded after a journal cursor; pass nextCursor to the next call.",
            """{"after":{"type":"integer"},"kinds":{"type":"array","items":{"type":"string"}},"count":{"type":"integer"}}"""
        )
    ];

    private static async Task<int> ServeMcpAsync(
        EditorCliMessageReader reader,
        EditorAutomationClient client,
        EditorHost? host,
        TimeSpan timeout,
        TextWriter output,
        CancellationTokenSource lifetime
    ) {
        while (true)
        {
            string? line = await PumpUntilAsync(reader.ReadAsync(lifetime.Token), host, lifetime);
            if (line is null)
            {
                return 0;
            }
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
                message = null;
            }
            if (message is null || message["method"] is not JsonValue methodValue || !methodValue.TryGetValue(out string? method))
            {
                await WriteMcpAsync(output, McpError(null, -32_700, "The message is not a JSON-RPC request."));
                continue;
            }
            JsonNode? id = message["id"]?.DeepClone();
            if (id is null)
            {
                // Notifications such as notifications/initialized need no reply.
                continue;
            }
            JsonObject parameters = message["params"] as JsonObject ?? [];
            JsonObject reply = method switch
            {
                "initialize" => McpResult(id, new JsonObject
                {
                    ["protocolVersion"] = parameters["protocolVersion"]?.GetValue<string>() ?? C_MCP_PROTOCOL_VERSION,
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = "inno-editor", ["version"] = "1" },
                    ["instructions"] = C_MCP_INSTRUCTIONS
                }),
                "ping" => McpResult(id, []),
                "tools/list" => McpResult(id, new JsonObject { ["tools"] = McpToolList() }),
                "tools/call" => McpResult(id, await CallMcpToolAsync(parameters, client, host, timeout, lifetime.Token)),
                _ => McpError(id, -32_601, $"The method '{method}' is not supported.")
            };
            await WriteMcpAsync(output, reply);
        }
    }

    private static JsonArray McpToolList()
    {
        var tools = new JsonArray();
        foreach ((string name, string description, string schema) in MCP_TOOLS)
        {
            string[] parts = schema.Split('|');
            var inputSchema = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = JsonNode.Parse(parts[0])
            };
            if (parts.Length > 1)
            {
                inputSchema["required"] = new JsonArray(parts[1]);
            }
            tools.Add(new JsonObject
            {
                ["name"] = name,
                ["description"] = description,
                ["inputSchema"] = inputSchema
            });
        }
        return tools;
    }

    private static async Task<JsonObject> CallMcpToolAsync(
        JsonObject parameters,
        EditorAutomationClient client,
        EditorHost? host,
        TimeSpan timeout,
        CancellationToken cancellationToken
    ) {
        string name = parameters["name"] is JsonValue value && value.TryGetValue(out string? text) ? text : string.Empty;
        if (Array.FindIndex(MCP_TOOLS, tool => tool.name == name) < 0)
        {
            return McpToolResult($"The tool '{name}' is unknown.", true);
        }
        JsonObject arguments = parameters["arguments"]?.DeepClone() as JsonObject ?? [];
        if (arguments.ContainsKey("operation") || arguments.ContainsKey("sessionID"))
        {
            return McpToolResult("Tool arguments must not select the operation or session.", true);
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
        EditorAutomationResponse response = await ExchangeAsync(request, client, host, timeout, cancellationToken);
        JsonObject result = McpToolResult(
            Encoding.UTF8.GetString(EditorAutomationProtocol.WriteResponse(response)),
            response.status is not "Succeeded" and not "Running"
        );
        if (request.operation == "execute" && request.action == EditorPreviewActionIDs.C_CAPTURE && response.status == "Succeeded")
        {
            ((JsonArray)result["content"]!).Add(await ReadCaptureContentAsync(request, response, cancellationToken));
        }
        return result;
    }

    private static async Task<JsonObject> ReadCaptureContentAsync(
        EditorAutomationRequest request,
        EditorAutomationResponse response,
        CancellationToken cancellationToken
    ) {
        if (!TryReadString(request.arguments, "path", out string requested)
            || !Path.IsPathFullyQualified(requested)
            || !string.Equals(Path.GetExtension(requested), ".png", StringComparison.OrdinalIgnoreCase)
            || response.data is not { ValueKind: JsonValueKind.Object } data
            || !data.TryGetProperty("values", out JsonElement values)
            || !TryReadString(values, "mimeType", out string mimeType)
            || mimeType != "image/png"
            || !TryReadString(values, "path", out string path)
            || path != Path.GetFullPath(requested)
        ) {
            return CaptureNotice("The capture result did not identify the requested PNG.");
        }
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
            long length = file.Length;
            if (length > C_MAX_MCP_IMAGE_BYTES)
            {
                return CaptureNotice("The PNG exceeds the 16 MiB inline image limit. Use the returned path.");
            }
            var png = new byte[(int)length];
            await file.ReadExactlyAsync(png, cancellationToken);
            if (!png.AsSpan().StartsWith<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
            {
                return CaptureNotice("The file at the returned path is no longer a PNG.");
            }
            return new JsonObject
            {
                ["type"] = "image",
                ["data"] = Convert.ToBase64String(png),
                ["mimeType"] = mimeType
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return CaptureNotice($"The PNG was saved, but could not be attached: {exception.Message}");
        }
    }

    private static bool TryReadString(
        JsonElement? value,
        string name,
        out string text
    ) {
        text = string.Empty;
        if (value is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(name, out JsonElement property)
            || property.ValueKind != JsonValueKind.String
        ) {
            return false;
        }
        text = property.GetString()!;
        return true;
    }

    private static JsonObject CaptureNotice(string text) => new() { ["type"] = "text", ["text"] = text };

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
