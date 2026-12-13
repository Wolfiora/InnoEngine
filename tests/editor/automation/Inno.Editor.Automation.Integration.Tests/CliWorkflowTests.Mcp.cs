using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace Inno.Editor.Automation.Integration.Tests;

public sealed partial class CliWorkflowTests
{
    [Fact]
    public async Task McpToolsForwardToTheSharedActionAndQueryProtocol()
    {
        string project = Path.Combine(m_root, "Project");
        Directory.CreateDirectory(Path.Combine(project, "Assets"));
        await using EditorProcess editor = await EditorProcess.OpenAsync(project);
        await using (CliProcess probe = editor.Attach("--mcp"))
        {
            const string PING_ID = "café";
            await probe.WriteAsync(new { jsonrpc = "2.0", id = PING_ID, method = "ping" });
            byte[] bytes = await probe.FinishAndReadRawOutputAsync();

            Assert.True(bytes.AsSpan().IndexOf("café"u8) >= 0);
            using JsonDocument ping = JsonDocument.Parse(bytes);
            Assert.Equal(PING_ID, ping.RootElement.GetProperty("id").GetString());
        }

        await using CliProcess server = editor.Attach("--mcp");
        JsonElement beforeInitialize = await server.SendAsync(new { jsonrpc = "2.0", id = 0, method = "tools/list" });
        Assert.Equal(-32_000, beforeInitialize.GetProperty("error").GetProperty("code").GetInt32());
        JsonElement initialized = await server.SendAsync(new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new { protocolVersion = "2999-01-01", capabilities = new { }, clientInfo = new { name = "tests", version = "1" } }
        });
        Assert.Equal("2025-06-18", initialized.GetProperty("result").GetProperty("protocolVersion").GetString());
        JsonElement beforeNotification = await server.SendAsync(new { jsonrpc = "2.0", id = 10, method = "tools/list" });
        Assert.Equal(-32_000, beforeNotification.GetProperty("error").GetProperty("code").GetInt32());
        await server.WriteAsync(new { jsonrpc = "2.0", method = "notifications/initialized" });

        JsonElement listed = await server.SendAsync(new { jsonrpc = "2.0", id = 2, method = "tools/list" });
        string[] tools =
        [
            .. listed.GetProperty("result")
                .GetProperty("tools")
                .EnumerateArray()
                .Select(static tool => tool.GetProperty("name").GetString()!)
        ];
        string[] expectedTools =
        [
            "actions",
            "describe",
            "queries",
            "query",
            "execute",
            "begin",
            "commit",
            "cancel",
            "operation",
            "batch",
            "events",
            "result"
        ];
        Assert.Equal(expectedTools, tools);

        JsonElement actions = Response(await server.SendAsync(Call(3, "actions", new { })), expectError: false);
        JsonElement create = actions.GetProperty("data")
            .EnumerateArray()
            .Single(static value => value.GetProperty("action").GetString() == "scene/create-scene");
        Assert.False(string.IsNullOrWhiteSpace(create.GetProperty("description").GetString()));

        Guid sceneRequestID = Guid.NewGuid();
        JsonElement scene = Response(
            await server.SendAsync(Call(4, "execute", new { action = "scene/create-scene", requestID = sceneRequestID })),
            expectError: false
        );
        JsonElement retained = Response(
            await server.SendAsync(Call(40, "result", new { resultRequestID = sceneRequestID })),
            expectError: false
        );
        Assert.Equal(scene.GetProperty("data").GetRawText(), retained.GetProperty("data").GetRawText());
        JsonElement reference = scene.GetProperty("data").GetProperty("objects")[0];
        JsonElement created = Response(
            await server.SendAsync(Call(5, "execute", new { action = "scene/create-game-object", targets = new[] { Target(reference) } })),
            expectError: false
        );
        Assert.Single(created.GetProperty("data").GetProperty("objects").EnumerateArray());
        JsonElement objects = Response(
            await server.SendAsync(Call(51, "query", new { query = "scene/objects", targets = new[] { Target(reference) } })),
            expectError: false
        );
        Assert.Single(objects.GetProperty("data").EnumerateArray());

        JsonElement history = Response(await server.SendAsync(Call(6, "query", new { query = "editor/history" })), expectError: false);
        Assert.Equal(2, history.GetProperty("data").GetProperty("undoCount").GetInt32());

        JsonElement preview = Response(
            await server.SendAsync(
                Call(
                    61,
                    "execute",
                    new { action = "preview/start", targets = new[] { Target(reference) }, arguments = new { paused = true } }
                )
            ),
            expectError: false
        );
        string image = Path.Combine(m_root, "Captures", "mcp.png");
        JsonElement captured = await server.SendAsync(
            Call(
                62,
                "execute",
                new
                {
                    action = "preview/capture",
                    targets = new[] { Target(preview.GetProperty("data").GetProperty("objects")[0]) },
                    arguments = new { path = image }
                }
            )
        );
        Assert.Equal("Unavailable", Response(captured, expectError: true).GetProperty("status").GetString());
        Assert.Single(captured.GetProperty("result").GetProperty("content").EnumerateArray());

        JsonElement missing = Response(
            await server.SendAsync(Call(7, "execute", new { action = "tests/missing-action" })),
            expectError: true
        );
        Assert.Equal("NotFound", missing.GetProperty("status").GetString());

        JsonElement selected = await server.SendAsync(Call(8, "execute", new { operation = "batch", action = "scene/create-scene" }));
        Assert.True(selected.GetProperty("result").GetProperty("isError").GetBoolean());

        JsonElement unknown = await server.SendAsync(new { jsonrpc = "2.0", id = 9, method = "resources/list" });
        Assert.Equal(-32_601, unknown.GetProperty("error").GetProperty("code").GetInt32());
        await server.FinishAsync();
    }

    private static object Call(
        int id,
        string tool,
        object arguments
    ) => new
    {
        jsonrpc = "2.0",
        id,
        method = "tools/call",
        @params = new { name = tool, arguments }
    };

    private static JsonElement Response(
        JsonElement reply,
        bool expectError
    ) {
        JsonElement result = reply.GetProperty("result");
        Assert.True(expectError == result.GetProperty("isError").GetBoolean(), result.GetRawText());
        using JsonDocument document = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        return document.RootElement.Clone();
    }
}
