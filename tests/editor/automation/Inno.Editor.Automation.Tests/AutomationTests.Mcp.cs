using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Xunit;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    /// <summary>
    /// Verifies small and maximum-size images use the same MCP codec, with explicit omissions for unsupported formats.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task McpReportsArtifactAvailabilityAndOmissionReason(bool maximumSize)
    {
        string discovery = Path.Combine(m_project, "McpArtifactEndpoints");
        await using var fixture = new AutomationServerFixture(Open, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var input = new McpInput();
        using var output = new McpOutput();
        Task<int> adapter = Task.Run(() => EditorCliApplication.Run(
            ["attach", "--session", session.sessionID.ToString("D"), "--discovery", discovery, "--mcp"],
            null,
            input,
            output,
            TextWriter.Null,
            budget.Token
        ));
        try
        {
            input.Send("""{"jsonrpc":"2.0","id":"initialize","method":"initialize","params":{"protocolVersion":"2025-06-18"}}""");
            Assert.Equal(
                "2025-06-18",
                (await output.ReadAsync(budget.Token)).GetProperty("result").GetProperty("protocolVersion").GetString()
            );
            input.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");

            Guid inlineRequest = Guid.NewGuid();
            string action = maximumSize ? "tests/automation-large-artifact" : "tests/automation-png-artifact";
            input.Send(
                $$$$"""{"jsonrpc":"2.0","id":"inline","method":"tools/call","params":{"name":"execute","arguments":{"action":"{{{{action}}}}","requestID":"{{{{inlineRequest:D}}}}"}}}"""
            );
            JsonElement inlineReply = await output.ReadAsync(budget.Token);
            JsonElement inlineResult = inlineReply.GetProperty("result");
            Assert.False(inlineResult.GetProperty("isError").GetBoolean());
            JsonElement inlineContent = inlineResult.GetProperty("content");
            using (JsonDocument inlineReceipt = JsonDocument.Parse(inlineContent[0].GetProperty("text").GetString()!))
            {
                Assert.Equal("Succeeded", inlineReceipt.RootElement.GetProperty("status").GetString());
                Assert.Equal(
                    "InlineAvailable",
                    inlineReceipt.RootElement
                        .GetProperty("artifact")
                        .GetProperty("disposition")
                        .GetProperty("kind")
                        .GetString()
                );
                Assert.Equal(
                    JsonValueKind.Null,
                    inlineReceipt.RootElement.GetProperty("artifact").GetProperty("base64").ValueKind
                );
            }
            Assert.Equal("image", inlineContent[1].GetProperty("type").GetString());
            Assert.Equal("image/png", inlineContent[1].GetProperty("mimeType").GetString());
            if (maximumSize)
            {
                Assert.InRange(Encoding.UTF8.GetByteCount(inlineReply.GetRawText()), 22_369_624, 22_369_624 + 256 * 1024);
                byte[] bytes = Convert.FromBase64String(inlineContent[1].GetProperty("data").GetString()!);
                Assert.Equal(AutomationLargeArtifactAction.C_BYTE_COUNT, bytes.Length);
                Assert.Equal(-1, bytes.AsSpan().IndexOfAnyExcept((byte)0xFB));
                return;
            }
            Assert.Equal(AutomationPngArtifactAction.C_BASE64, inlineContent[1].GetProperty("data").GetString());

            Guid omittedRequest = Guid.NewGuid();
            input.Send(
                $$$$"""{"jsonrpc":"2.0","id":"omitted","method":"tools/call","params":{"name":"execute","arguments":{"action":"tests/automation-artifact","requestID":"{{{{omittedRequest:D}}}}"}}}"""
            );
            JsonElement omittedResult = (await output.ReadAsync(budget.Token)).GetProperty("result");
            Assert.False(omittedResult.GetProperty("isError").GetBoolean());
            JsonElement omittedContent = omittedResult.GetProperty("content");
            using JsonDocument omittedReceipt = JsonDocument.Parse(omittedContent[0].GetProperty("text").GetString()!);
            Assert.Equal("Succeeded", omittedReceipt.RootElement.GetProperty("status").GetString());
            Assert.Equal(string.Empty, omittedReceipt.RootElement.GetProperty("message").GetString());
            Assert.Equal(
                "saved",
                omittedReceipt.RootElement
                    .GetProperty("data")
                    .GetProperty("values")
                    .GetProperty("publication")
                    .GetString()
            );
            Assert.Equal(
                "Omitted",
                omittedReceipt.RootElement
                    .GetProperty("artifact")
                    .GetProperty("disposition")
                    .GetProperty("kind")
                    .GetString()
            );
            Assert.Equal(
                "UnsupportedFormat",
                omittedReceipt.RootElement
                    .GetProperty("artifact")
                    .GetProperty("disposition")
                    .GetProperty("reason")
                    .GetString()
            );
            Assert.Equal(
                "The artifact format is not supported inline.",
                omittedContent[1].GetProperty("text").GetString()
            );
        }
        finally
        {
            input.Complete();
            await adapter.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>
    /// Verifies protocol readiness and cancellation without affecting an independent edit.
    /// </summary>
    [Fact]
    public async Task McpCancelsOnlyTheMatchingRequestAndKeepsTheEditOpen()
    {
        string discovery = Path.Combine(m_project, "McpEndpoints");
        await using var fixture = new AutomationServerFixture(Open, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient observer = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        using var input = new McpInput();
        using var output = new McpOutput();
        Task<int> adapter = Task.Run(() => EditorCliApplication.Run(
            ["attach", "--session", session.sessionID.ToString("D"), "--discovery", discovery, "--mcp"],
            null,
            input,
            output,
            TextWriter.Null,
            budget.Token
        ));
        try
        {
            input.Send("""{"jsonrpc":"2.0","id":0,"method":"tools/list"}""");
            Assert.Equal(-32_000, (await output.ReadAsync(budget.Token)).GetProperty("error").GetProperty("code").GetInt32());
            input.Send("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"invalid"}}""");
            Assert.Equal(-32_602, (await output.ReadAsync(budget.Token)).GetProperty("error").GetProperty("code").GetInt32());
            input.Send("""{"jsonrpc":"2.0","id":2,"method":"initialize","params":{"protocolVersion":"2999-01-01"}}""");
            Assert.Equal(
                "2025-06-18",
                (await output.ReadAsync(budget.Token)).GetProperty("result").GetProperty("protocolVersion").GetString()
            );
            input.Send("""{"jsonrpc":"2.0","id":"not-ready","method":"tools/list"}""");
            Assert.Equal(-32_000, (await output.ReadAsync(budget.Token)).GetProperty("error").GetProperty("code").GetInt32());
            input.Send("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            input.Send("""{"jsonrpc":"2.0","id":3,"method":"tools/list"}""");
            JsonElement tools = (await output.ReadAsync(budget.Token)).GetProperty("result").GetProperty("tools");
            string[] toolNames = tools.EnumerateArray()
                .Select(static tool => tool.GetProperty("name").GetString()!)
                .ToArray();
            string[] expectedToolNames =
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
            Assert.Equal(expectedToolNames, toolNames);
            JsonElement executeSchema = tools.EnumerateArray()
                .Single(tool => tool.GetProperty("name").GetString() == "execute")
                .GetProperty("inputSchema");
            Assert.Equal("uuid", executeSchema.GetProperty("properties").GetProperty("requestID").GetProperty("format").GetString());
            Assert.True(executeSchema.GetProperty("properties").TryGetProperty("operationID", out _));
            JsonElement targets = executeSchema.GetProperty("properties").GetProperty("targets").GetProperty("items");
            Assert.Equal("integer", targets.GetProperty("properties").GetProperty("runtimeID").GetProperty("type").GetString());
            JsonElement batchStepSchema = tools.EnumerateArray()
                .Single(tool => tool.GetProperty("name").GetString() == "batch")
                .GetProperty("inputSchema")
                .GetProperty("properties")
                .GetProperty("steps")
                .GetProperty("items")
                .GetProperty("properties");
            Assert.False(batchStepSchema.TryGetProperty("operationID", out _));
            Assert.True(batchStepSchema.TryGetProperty("expectedGeneration", out _));
            JsonElement receiptSchema = tools.EnumerateArray()
                .Single(tool => tool.GetProperty("name").GetString() == "result")
                .GetProperty("inputSchema");
            Assert.Equal("resultRequestID", Assert.Single(receiptSchema.GetProperty("required").EnumerateArray()).GetString());
            input.Send(
                """{"jsonrpc":"2.0","id":"unknown-field","method":"tools/call","params":{"name":"actions","arguments":{"operation":"commit"}}}"""
            );
            Assert.True((await output.ReadAsync(budget.Token)).GetProperty("result").GetProperty("isError").GetBoolean());
            input.Send("""{"jsonrpc":"2.0","id":"actions","method":"tools/call","params":{"name":"actions","arguments":{}}}""");
            using JsonDocument actionReply = JsonDocument.Parse(
                (await output.ReadAsync(budget.Token)).GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!
            );
            Assert.Equal("Succeeded", actionReply.RootElement.GetProperty("status").GetString());
            Guid request = Guid.NewGuid();
            input.Send($$$$"""
                {"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"execute","arguments":{"action":"tests/automation-cancelable","requestID":"{{{{request:D}}}}"}}}
                """);
            EditorAutomationResponse observed;
            do
            {
                observed = await observer.SendAsync(ResultRequest(session, request), budget.Token);
            }
            while (observed.status == "NotFound");
            Assert.Equal("Running", observed.status);
            var begin = new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "begin",
                name = "Independent edit"
            };
            EditorAutomationResponse begun = await observer.SendAsync(begin, budget.Token);
            Assert.Equal("Succeeded", begun.status);
            Assert.Equal((int)EditorActionStatus.Running, begun.data!.Value.GetProperty("status").GetInt32());
            Guid edit = begun.data!.Value.GetProperty("operationID").GetGuid();
            EditorAutomationResponse activeEdit = await observer.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "operation",
                operationID = edit
            }, budget.Token);
            Assert.Equal("Succeeded", activeEdit.status);
            Assert.Equal((int)EditorActionStatus.Running, activeEdit.data!.Value.GetProperty("status").GetInt32());
            input.Send("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":"4"}}""");
            input.Send("""{"jsonrpc":"2.0","id":"barrier","method":"ping"}""");
            Assert.Equal("barrier", (await output.ReadAsync(budget.Token)).GetProperty("id").GetString());
            Assert.Equal("Running", (await observer.SendAsync(ResultRequest(session, request), budget.Token)).status);
            input.Send("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":4}}""");
            do
            {
                observed = await observer.SendAsync(ResultRequest(session, request), budget.Token);
            }
            while (observed.status == "Running");
            Assert.Equal("Canceled", observed.status);

            EditorAutomationResponse committed = await observer.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "commit",
                operationID = edit
            }, budget.Token);
            Assert.Equal("Succeeded", committed.status);
            EditorAutomationResponse retained = await observer.SendAsync(ResultRequest(session, begin.requestID), budget.Token);
            Assert.Equal("Succeeded", retained.status);
            Assert.Equal(edit, retained.data!.Value.GetProperty("operationID").GetGuid());
            EditorAutomationResponse replayed = await observer.SendAsync(begin, budget.Token);
            Assert.Equal("Succeeded", replayed.status);
            Assert.Equal(edit, replayed.data!.Value.GetProperty("operationID").GetGuid());
            input.Send("""{"jsonrpc":"2.0","id":"alive","method":"ping"}""");
            Assert.Equal("alive", (await output.ReadAsync(budget.Token)).GetProperty("id").GetString());
            JsonElement receipt;
            do
            {
                input.Send($$$$"""
                    {"jsonrpc":"2.0","id":"receipt","method":"tools/call","params":{"name":"result","arguments":{"resultRequestID":"{{{{request:D}}}}"}}}
                    """);
                receipt = await output.ReadAsync(budget.Token);
            }
            while (receipt.TryGetProperty("error", out _));
            string receiptText = receipt.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
            using JsonDocument parsed = JsonDocument.Parse(receiptText);
            Assert.Equal("Canceled", parsed.RootElement.GetProperty("status").GetString());
            input.Complete();
            Assert.Equal(0, await adapter.WaitAsync(budget.Token));
        }
        finally
        {
            budget.Cancel();
            await adapter.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    /// <summary>
    /// Verifies that closing stdin does not discard an admitted tool call's final reply.
    /// </summary>
    [Fact]
    public async Task McpDeliversDeferredToolReplyAfterInputCloses()
    {
        string discovery = Path.Combine(m_project, "McpEofEndpoints");
        await using var fixture = new AutomationServerFixture(Open, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string messages = string.Join(
            '\n',
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18"}}""",
            """{"jsonrpc":"2.0","method":"notifications/initialized"}""",
            """{"jsonrpc":"2.0","id":"deferred","method":"tools/call","params":{"name":"execute","arguments":"""
            + """{"action":"tests/automation-deferred"}}}"""
        );
        using var input = new StringReader(messages);
        using var output = new StringWriter();
        int exitCode = await Task.Run(
            () => EditorCliApplication.Run(
                ["attach", "--session", session.sessionID.ToString("D"), "--discovery", discovery, "--mcp"],
                null,
                input,
                output,
                TextWriter.Null,
                budget.Token
            )
        );
        Assert.Equal(0, exitCode);
        string[] replies = output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, replies.Length);
        using JsonDocument reply = JsonDocument.Parse(replies[1]);
        Assert.Equal("deferred", reply.RootElement.GetProperty("id").GetString());
        JsonElement result = reply.RootElement.GetProperty("result");
        Assert.False(result.GetProperty("isError").GetBoolean());
        using JsonDocument receipt = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        Assert.Equal("Succeeded", receipt.RootElement.GetProperty("status").GetString());
    }

    private sealed class McpInput : TextReader
    {
        private readonly Channel<string> m_lines = Channel.CreateUnbounded<string>();

        public override async ValueTask<int> ReadAsync(
            Memory<char> buffer,
            CancellationToken cancellationToken = default
        ) {
            if (!await m_lines.Reader.WaitToReadAsync(cancellationToken))
            {
                return 0;
            }
            string line = await m_lines.Reader.ReadAsync(cancellationToken);
            line.AsMemory().CopyTo(buffer);
            return line.Length;
        }

        internal void Send(string line) => Assert.True(m_lines.Writer.TryWrite(line + "\n"));

        internal void Complete() => m_lines.Writer.Complete();
    }

    private sealed class McpOutput : StringWriter
    {
        private readonly Channel<JsonElement> m_lines = Channel.CreateUnbounded<JsonElement>();

        public override Task WriteLineAsync(string? line)
        {
            Assert.True(m_lines.Writer.TryWrite(JsonSerializer.Deserialize<JsonElement>(line!)));
            return Task.CompletedTask;
        }

        internal ValueTask<JsonElement> ReadAsync(CancellationToken cancellationToken)
            => m_lines.Reader.ReadAsync(cancellationToken);
    }
}
