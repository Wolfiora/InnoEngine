using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.Execution;
using Inno.Editor.Interactions;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    [Fact]
    public async Task ProjectHandoffRejectsAnotherProjectOnTheLivePipeAndKeepsTheOriginalConnectionUsable()
    {
        string discovery = Path.Combine(m_project, "ProjectEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient current = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var stale = new EditorAutomationSession
        {
            sessionID = session.sessionID,
            processID = session.processID,
            startedAt = session.startedAt,
            projectDirectory = Path.Combine(m_project, "Other"),
            pipeName = session.pipeName
        };

        await Assert.ThrowsAsync<InvalidDataException>(() => EditorAutomationClient.ConnectAsync(stale, budget.Token));
        EditorAutomationResponse catalog = await current.SendAsync(SessionRequest(session, "queries"), budget.Token);
        Assert.Equal("Succeeded", catalog.status);
        Assert.Equal(session.sessionID, catalog.sessionID);
    }

    [Fact]
    public async Task AttachedCliBindsUnaddressedCatalogRequestsToTheSelectedLiveProject()
    {
        string discovery = Path.Combine(m_project, "SharedDiscovery");
        await using var first = new AutomationServerFixture(Path.Combine(m_project, "First"), discovery);
        await using var second = new AutomationServerFixture(Path.Combine(m_project, "Second"), discovery);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        EditorAutomationSession original = await first.ready.WaitAsync(budget.Token);
        EditorAutomationSession other = await second.ready.WaitAsync(budget.Token);
        Assert.NotEqual(original.sessionID, other.sessionID);
        Guid missing = Guid.NewGuid();
        string record = Path.Combine(discovery, missing.ToString("N") + ".json");
        var stale = new EditorAutomationSession
        {
            sessionID = missing,
            pipeName = "inno-" + missing.ToString("N"),
            projectDirectory = m_project,
            processID = int.MaxValue,
            startedAt = DateTimeOffset.UtcNow
        };
        await File.WriteAllBytesAsync(record, JsonSerializer.SerializeToUtf8Bytes(stale), budget.Token);
        using var listing = new StringWriter();
        using var diagnostics = new StringWriter();
        int result = await m_editorCliApplication.RunAsync(
            ["sessions", "list", "--discovery", discovery],
            TextReader.Null,
            listing,
            diagnostics,
            budget.Token
        );
        Assert.True(result == 0, diagnostics.ToString());
        Assert.Contains(original.sessionID.ToString("D"), listing.ToString(), StringComparison.Ordinal);
        Assert.Contains(other.sessionID.ToString("D"), listing.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(record));
        await Task.WhenAll(QueryAsync(original), QueryAsync(other));

        async Task QueryAsync(EditorAutomationSession session)
        {
            using var input = new StringReader("{\"operation\":\"queries\"}\n");
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exitCode = await m_editorCliApplication.RunAsync(
                ["attach", "--session", session.sessionID.ToString("D"), "--discovery", discovery, "--stdio"],
                input,
                output,
                error,
                budget.Token
            );
            Assert.True(exitCode == 0, error.ToString());
            Assert.Contains(session.projectDirectory, error.ToString(), StringComparison.Ordinal);
            EditorAutomationResponse response = m_editorAutomationProtocol.ReadResponse(Encoding.UTF8.GetBytes(output.ToString()));
            Assert.Equal(session.sessionID, response.sessionID);
            Assert.Equal("Succeeded", response.status);
        }
    }

    [Fact]
    public async Task DeferredActionReportsRunningUntilALaterFrameDeliversItsRetainedOutcome()
    {
        string discovery = Path.Combine(m_project, "DeferredEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient owner = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        using EditorAutomationClient observer = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var deferred = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = "tests/automation-deferred"
        };
        Task<EditorAutomationResponse> outcome = owner.SendAsync(deferred, budget.Token);
        EditorAutomationResponse running;
        do
        {
            running = await observer.SendAsync(ResultRequest(session, deferred.requestID), budget.Token);
        }
        while ((running.status == "NotFound"
                || (running.status == "Running" && running.data?.GetProperty("requestState").GetString() != "Deferred"))
               && !outcome.IsCompleted);
        Assert.Equal("Running", running.status);
        Assert.Equal("Deferred", running.data?.GetProperty("requestState").GetString());
        Assert.False(outcome.IsCompleted);
        Assert.Equal("Succeeded", (await outcome).status);
        Assert.Equal("Succeeded", (await observer.SendAsync(ResultRequest(session, deferred.requestID), budget.Token)).status);
    }

    [Fact]
    public async Task OversizedDeferredReceiptReleasesTheArtifactAndRetainsATerminalOutcome()
    {
        string discovery = Path.Combine(m_project, "OversizedDeferredEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient owner = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        using EditorAutomationClient observer = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        fixture.completion.Begin();
        var deferred = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = "tests/automation-deferred-completion"
        };
        Task<EditorAutomationResponse> outcome = owner.SendAsync(deferred, budget.Token);
        EditorAutomationResponse running;
        do
        {
            running = await observer.SendAsync(ResultRequest(session, deferred.requestID), budget.Token);
        }
        while ((running.status == "NotFound" || running.data?.GetProperty("requestState").GetString() != "Deferred")
               && !outcome.IsCompleted);
        Assert.Equal("Deferred", running.data?.GetProperty("requestState").GetString());
        EditorAutomationResponse pending = await ReadReceiptAsync(0);
        Assert.Equal("Running", pending.status);
        Assert.Equal("Deferred", pending.data?.GetProperty("requestState").GetString());
        Assert.False(outcome.IsCompleted);
        EditorActionArtifact payload = EditorActionArtifact.FromOwnedBytes("image/png", [1, 2, 3]);
        fixture.completion.Complete(
            EditorActionResult.SuccessWithArtifact(
                new Dictionary<string, string> { ["value"] = new string('x', EditorAutomationProtocol.MAX_MESSAGE_BYTES) },
                payload
            )
        );

        EditorAutomationResponse terminal = await outcome;
        Assert.Equal("Indeterminate", terminal.status);
        Assert.Null(terminal.artifact);
        Assert.True(payload.bytes.IsEmpty);
        Assert.Equal("Indeterminate", (await owner.SendAsync(deferred, budget.Token)).status);
        Assert.Equal("Indeterminate", (await observer.SendAsync(ResultRequest(session, deferred.requestID), budget.Token)).status);
        EditorAutomationResponse retained = await ReadReceiptAsync(1);
        Assert.Equal(terminal.status, retained.status);
        Assert.Equal(terminal.message, retained.message);
        Assert.Equal("Succeeded", (await owner.SendAsync(SessionRequest(session, "actions"), budget.Token)).status);

        async Task<EditorAutomationResponse> ReadReceiptAsync(int expectedExitCode)
        {
            EditorAutomationRequest request = ResultRequest(session, deferred.requestID);
            using var input = new StringReader(Encoding.UTF8.GetString(m_editorAutomationProtocol.WriteRequest(request)) + "\n");
            using var output = new StringWriter();
            using var error = new StringWriter();
            int exitCode = await m_editorCliApplication.RunAsync(
                ["attach", "--session", session.sessionID.ToString("D"), "--discovery", discovery, "--stdio"],
                input,
                output,
                error,
                budget.Token
            );
            Assert.Equal(expectedExitCode, exitCode);
            EditorAutomationResponse response = m_editorAutomationProtocol.ReadResponse(Encoding.UTF8.GetBytes(output.ToString()));
            Assert.Equal(request.requestID, response.requestID);
            return response;
        }
    }

    /// <summary>
    /// Verifies that a saturated business queue does not prevent cancellation of an admitted request.
    /// </summary>
    [Fact]
    public Task CancelControlIsAdmittedWhileTheBusinessQueueIsFull()
        => Task.Factory.StartNew(ExerciseSaturatedQueue, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    [Fact]
    public async Task ArtifactBytesBelongToTheOriginatingConnectionButReceiptsSurviveDisconnect()
    {
        string discovery = Path.Combine(m_project, "ArtifactEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient owner = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        using EditorAutomationClient observer = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var execute = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = "tests/automation-artifact"
        };

        EditorAutomationResponse produced = await owner.SendAsync(execute, budget.Token);
        Assert.Equal("Succeeded", produced.status);
        Assert.NotNull(produced.artifact);
        Assert.Equal("application/octet-stream", produced.artifact.mediaType);
        Assert.Equal(3, produced.artifact.byteCount);
        Assert.Equal("AQID", produced.artifact.base64);
        Assert.Equal(new EditorAutomationArtifactDisposition.InlineAvailable(), produced.artifact.disposition);
        Assert.Equal(string.Empty, produced.message);
        Assert.Equal("saved", produced.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        EditorAutomationResponse replay = await owner.SendAsync(
            ResultRequest(session, execute.requestID),
            budget.Token
        );
        Assert.Equal(produced.artifact, replay.artifact);
        Assert.Equal(produced.status, replay.status);
        Assert.Equal(produced.message, replay.message);
        Assert.Equal("saved", replay.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        EditorAutomationResponse foreign = await observer.SendAsync(ResultRequest(session, execute.requestID), budget.Token);
        Assert.Equal("Succeeded", foreign.status);
        Assert.Equal(string.Empty, foreign.message);
        Assert.Equal("saved", foreign.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Null(foreign.artifact!.base64);
        Assert.Equal(
            new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.ReadFailure),
            foreign.artifact.disposition
        );
        EditorAutomationResponse ownerAfterForeignRead = await owner.SendAsync(
            ResultRequest(session, execute.requestID),
            budget.Token
        );
        Assert.Equal(produced.artifact, ownerAfterForeignRead.artifact);

        EditorAutomationRequest oversized = execute with
        {
            requestID = Guid.NewGuid(),
            action = "tests/automation-large-artifact"
        };
        EditorAutomationResponse saved = await owner.SendAsync(oversized, budget.Token);
        Assert.Equal("Succeeded", saved.status);
        Assert.Equal(AutomationLargeArtifactAction.BYTE_COUNT, Assert.IsType<EditorAutomationArtifact>(saved.artifact).byteCount);
        Assert.Null(saved.artifact.base64);
        Assert.Equal(
            new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.QuotaExhausted),
            saved.artifact.disposition
        );
        EditorAutomationResponse savedReceipt = await owner.SendAsync(ResultRequest(session, oversized.requestID), budget.Token);
        Assert.Equal("Succeeded", savedReceipt.status);
        Assert.Equal(string.Empty, savedReceipt.message);
        Assert.Equal("saved", savedReceipt.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Equal(saved.artifact, savedReceipt.artifact);

        owner.Dispose();
        using EditorAutomationClient reconnected = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        EditorAutomationResponse receipt = await reconnected.SendAsync(execute, budget.Token);
        Assert.Equal("Succeeded", receipt.status);
        Assert.Equal(string.Empty, receipt.message);
        Assert.Equal("saved", receipt.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Equal(foreign.artifact, receipt.artifact);
    }

    [Fact]
    public async Task UnbufferedArtifactIsExplicitQuotaOmissionWithoutChangingSuccessfulReceipt()
    {
        string discovery = Path.Combine(m_project, "MissingArtifactEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient owner = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        EditorAutomationResponse response = await owner.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = "tests/automation-missing-artifact"
        }, budget.Token);

        Assert.Equal("Succeeded", response.status);
        Assert.Equal(string.Empty, response.message);
        Assert.Equal("saved", response.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Equal(AutomationMissingArtifactPayloadAction.BYTE_COUNT, response.artifact!.byteCount);
        Assert.Null(response.artifact.base64);
        Assert.Equal(
            new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.QuotaExhausted),
            response.artifact.disposition
        );
    }

    [Fact]
    public async Task UnsupportedArtifactRemainsInlineOverTransport()
    {
        string discovery = Path.Combine(m_project, "UnsupportedArtifactEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient owner = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var execute = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = "tests/automation-artifact"
        };

        EditorAutomationResponse produced = await owner.SendAsync(execute, budget.Token);
        Assert.Equal("Succeeded", produced.status);
        Assert.Equal(string.Empty, produced.message);
        Assert.Equal("saved", produced.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        EditorAutomationArtifact artifact = Assert.IsType<EditorAutomationArtifact>(produced.artifact);
        Assert.Equal("application/octet-stream", artifact.mediaType);
        Assert.Equal("AQID", artifact.base64);
        Assert.Equal(new EditorAutomationArtifactDisposition.InlineAvailable(), artifact.disposition);

        EditorAutomationResponse replay = await owner.SendAsync(
            ResultRequest(session, execute.requestID),
            budget.Token
        );
        Assert.Equal("Succeeded", replay.status);
        Assert.Equal(produced.message, replay.message);
        Assert.Equal("saved", replay.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Equal(artifact, replay.artifact);
    }

    [Fact]
    public async Task ExpiredArtifactBytesAreOmittedWithoutChangingSuccessfulReceipt()
    {
        string discovery = Path.Combine(m_project, "ExpiredArtifactEndpoints");
        var clock = new ArtifactClock();
        await using var fixture = new AutomationServerFixture(m_project, discovery, artifactClock: clock);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient owner = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var execute = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = "tests/automation-artifact"
        };

        EditorAutomationResponse produced = await owner.SendAsync(execute, budget.Token);
        Assert.Equal("Succeeded", produced.status);
        Assert.Equal("AQID", produced.artifact!.base64);
        Assert.Equal(new EditorAutomationArtifactDisposition.InlineAvailable(), produced.artifact!.disposition);
        clock.Advance(TimeSpan.FromSeconds(60));

        EditorAutomationResponse replay = await owner.SendAsync(
            ResultRequest(session, execute.requestID),
            budget.Token
        );
        Assert.Equal("Succeeded", replay.status);
        Assert.Equal(produced.message, replay.message);
        Assert.Equal("saved", replay.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Null(replay.artifact!.base64);
        Assert.Equal(
            new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.Expired),
            replay.artifact.disposition
        );
    }

    /// <summary>
    /// Verifies that saturating one connection's byte budget preserves metadata and leaves another connection's budget available.
    /// </summary>
    [Fact]
    public async Task FullArtifactBudgetRetainsReceiptsWithoutTakingAnotherConnectionsBudget()
    {
        string discovery = Path.Combine(m_project, "ArtifactBudgetEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using EditorAutomationClient owner = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        using EditorAutomationClient other = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var request = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            operation = "execute",
            action = "tests/automation-retainable-artifact"
        };

        const int CONNECTION_RETAINED_BYTES = 16 * 1024 * 1024;
        Guid firstRequestID = Guid.Empty;
        EditorAutomationResponse? firstResponse = null;
        EditorAutomationArtifact? firstArtifact = null;
        for (int index = 0; index < CONNECTION_RETAINED_BYTES / AutomationRetainableArtifactAction.BYTE_COUNT; index++)
        {
            Guid requestID = Guid.NewGuid();
            EditorAutomationResponse response = await owner.SendAsync(request with { requestID = requestID }, budget.Token);
            Assert.Equal("Succeeded", response.status);
            EditorAutomationArtifact artifact = Assert.IsType<EditorAutomationArtifact>(response.artifact);
            Assert.Equal(AutomationRetainableArtifactAction.BYTE_COUNT, artifact.byteCount);
            Assert.NotNull(artifact.base64);
            Assert.Equal(new EditorAutomationArtifactDisposition.InlineAvailable(), artifact.disposition);
            if (index == 0)
            {
                firstRequestID = requestID;
                firstResponse = response;
                firstArtifact = artifact;
            }
        }

        Guid overflowID = Guid.NewGuid();
        EditorAutomationResponse overflow = await owner.SendAsync(request with { requestID = overflowID }, budget.Token);
        Assert.Equal("Succeeded", overflow.status);
        EditorAutomationArtifact metadata = Assert.IsType<EditorAutomationArtifact>(overflow.artifact);
        Assert.Equal(AutomationRetainableArtifactAction.BYTE_COUNT, metadata.byteCount);
        Assert.Null(metadata.base64);
        Assert.Equal(
            new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.QuotaExhausted),
            metadata.disposition
        );
        EditorAutomationResponse replay = await owner.SendAsync(ResultRequest(session, overflowID), budget.Token);
        Assert.Equal("Succeeded", replay.status);
        Assert.Equal(string.Empty, replay.message);
        Assert.Equal("saved", replay.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Equal(metadata, replay.artifact);

        EditorAutomationResponse original = Assert.IsType<EditorAutomationResponse>(firstResponse);
        EditorAutomationArtifact originalArtifact = Assert.IsType<EditorAutomationArtifact>(firstArtifact);
        EditorAutomationResponse earlier = await owner.SendAsync(ResultRequest(session, firstRequestID), budget.Token);
        Assert.Equal("Succeeded", earlier.status);
        Assert.Equal(original.message, earlier.message);
        Assert.Equal("saved", earlier.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Equal(originalArtifact, earlier.artifact);
        Assert.Equal(originalArtifact.base64, earlier.artifact!.base64);

        EditorAutomationResponse independent = await other.SendAsync(request with { requestID = Guid.NewGuid() }, budget.Token);
        Assert.Equal("Succeeded", independent.status);
        EditorAutomationArtifact independentArtifact = Assert.IsType<EditorAutomationArtifact>(independent.artifact);
        Assert.NotNull(independentArtifact.base64);
        Assert.Equal(new EditorAutomationArtifactDisposition.InlineAvailable(), independentArtifact.disposition);
    }

    [Fact]
    public async Task AttachedCliPreservesBoundedInlineArtifactBytes()
    {
        string discovery = Path.Combine(m_project, "CliArtifactEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        EditorAutomationRequest request = SessionRequest(session, "execute") with { action = "tests/automation-large-artifact" };
        using var input = new StringReader(Encoding.UTF8.GetString(m_editorAutomationProtocol.WriteRequest(request)) + "\n");
        using var output = new StringWriter();
        using var error = new StringWriter();
        int exitCode = await m_editorCliApplication.RunAsync(
            ["attach", "--session", session.sessionID.ToString("D"), "--discovery", discovery, "--stdio"],
            input,
            output,
            error,
            budget.Token
        );

        Assert.True(exitCode == 0, error.ToString());
        byte[] serialized = Encoding.UTF8.GetBytes(output.ToString().TrimEnd());
        Assert.InRange(serialized.Length, 22_369_624, 22_369_624 + 256 * 1024);
        EditorAutomationResponse response = m_editorAutomationProtocol.ReadResponse(serialized);
        Assert.Equal(request.requestID, response.requestID);
        Assert.Equal("Succeeded", response.status);
        EditorAutomationArtifact artifact = Assert.IsType<EditorAutomationArtifact>(response.artifact);
        Assert.IsType<EditorAutomationArtifactDisposition.InlineAvailable>(artifact.disposition);
        Assert.Contains("+", artifact.base64!);
        byte[] payload = Convert.FromBase64String(artifact.base64!);
        Assert.Equal(AutomationLargeArtifactAction.BYTE_COUNT, payload.Length);
        Assert.Equal(-1, payload.AsSpan().IndexOfAnyExcept((byte)0xFB));
    }

    [Fact]
    public async Task SlowArtifactReaderExhaustsStagingWithoutLosingReceiptsOrBlockingOtherConnections()
    {
        string discovery = Path.Combine(m_project, "ArtifactStagingEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var pipe = new NamedPipeClientStream(".", session.pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(budget.Token);
        using EditorAutomationClient observer = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        EditorAutomationRequest first = SessionRequest(session, "execute") with { action = "tests/automation-staging-artifact" };
        EditorAutomationRequest second = first with { requestID = Guid.NewGuid() };

        await WriteFrameAsync(pipe, first, budget.Token);
        await WriteFrameAsync(pipe, second, budget.Token);
        EditorAutomationResponse receipt;
        do
        {
            receipt = await observer.SendAsync(ResultRequest(session, second.requestID), budget.Token);
        }
        while (receipt.status is "NotFound" or "Running");
        Assert.Equal("Succeeded", receipt.status);
        Assert.Equal("Succeeded", (await observer.SendAsync(SessionRequest(session, "actions"), budget.Token)).status);

        EditorAutomationResponse firstReply = await ReadFrameAsync(pipe, budget.Token);
        Assert.Equal(first.requestID, firstReply.requestID);
        byte[] payload = Convert.FromBase64String(firstReply.artifact!.base64!);
        Assert.Equal(AutomationStagingArtifactAction.BYTE_COUNT, payload.Length);
        Assert.Equal(0xFB, payload[^1]);
        EditorAutomationResponse secondReply = await ReadFrameAsync(pipe, budget.Token);
        Assert.Equal(second.requestID, secondReply.requestID);
        Assert.Equal("Succeeded", secondReply.status);
        Assert.Equal("saved", secondReply.data!.Value.GetProperty("values").GetProperty("publication").GetString());
        Assert.Null(secondReply.artifact!.base64);
        Assert.Equal(
            new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.QuotaExhausted),
            secondReply.artifact.disposition
        );
        await WriteFrameAsync(pipe, ResultRequest(session, second.requestID), budget.Token);
        EditorAutomationResponse replay = await ReadFrameAsync(pipe, budget.Token);
        Assert.Equal("Succeeded", replay.status);
        Assert.Equal(firstReply.artifact, replay.artifact);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SlowArtifactReadersReturnTheirHostBudget(
        bool disconnect,
        bool fillRetainedBudget
    ) {
        string discovery = Path.Combine(m_project, "HostArtifactStagingEndpoints");
        await using var fixture = new AutomationServerFixture(m_project, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient contender = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var peers = new NamedPipeClientStream[4];
        string action = fillRetainedBudget ? "tests/automation-large-artifact" : "tests/automation-staging-artifact";
        try
        {
            for (int index = 0; index < peers.Length; index++)
            {
                var peer = new NamedPipeClientStream(".", session.pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                peers[index] = peer;
                await peer.ConnectAsync(budget.Token);
                EditorAutomationRequest request = SessionRequest(session, "execute") with { action = action };
                await WriteFrameAsync(peer, request, budget.Token);
                EditorAutomationResponse receipt;
                do
                {
                    receipt = await contender.SendAsync(ResultRequest(session, request.requestID), budget.Token);
                }
                while (receipt.status is "NotFound" or "Running");
                Assert.Equal("Succeeded", receipt.status);
            }

            EditorAutomationRequest blocked = SessionRequest(session, "execute") with { action = "tests/automation-staging-artifact" };
            EditorAutomationResponse omitted = await contender.SendAsync(blocked, budget.Token);
            Assert.Equal("Succeeded", omitted.status);
            Assert.Equal(
                new EditorAutomationArtifactDisposition.Omitted(EditorAutomationArtifactOmissionReason.QuotaExhausted),
                omitted.artifact?.disposition
            );
            if (disconnect)
            {
                foreach (NamedPipeClientStream peer in peers)
                {
                    peer.Dispose();
                }
            }
            EditorAutomationResponse replay;
            do
            {
                await Task.Delay(10, budget.Token);
                EditorAutomationRequest retry = fillRetainedBudget
                                                ? blocked with { requestID = Guid.NewGuid() }
                                                : ResultRequest(session, blocked.requestID);
                replay = await contender.SendAsync(retry, budget.Token);
            }
            while (replay.artifact?.disposition is EditorAutomationArtifactDisposition.Omitted
                   { reason: EditorAutomationArtifactOmissionReason.QuotaExhausted });
            Assert.Equal("Succeeded", replay.status);
            Assert.IsType<EditorAutomationArtifactDisposition.InlineAvailable>(replay.artifact?.disposition);
        }
        finally
        {
            foreach (NamedPipeClientStream? peer in peers)
            {
                peer?.Dispose();
            }
        }
    }

    [Fact]
    public async Task LocalTransportReplaysCommittedResultsAndNeverReexecutesEvictedRequests()
    {
        string discovery = Path.Combine(m_project, "EndpointRecords");
        await using var fixture = new AutomationServerFixture(m_project, discovery, cacheBytes: 1024);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(session.sessionID, Assert.Single(m_editorAutomationSessions.Discover(discovery)).sessionID);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient client = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var create = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = AutomationTransportProbe.CREATE
        };
        EditorAutomationResponse first = await client.SendAsync(create, budget.Token);
        Assert.Equal("Succeeded", first.status);
        EditorAutomationResponse repeated = await client.SendAsync(create, budget.Token);
        Assert.Equal(first.data!.Value.GetRawText(), repeated.data!.Value.GetRawText());
        EditorAutomationResponse queried = await client.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "result",
            resultRequestID = create.requestID
        }, budget.Token);
        Assert.Equal("Succeeded", queried.status);
        var changed = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = create.requestID,
            operation = "execute",
            action = "editor/undo"
        };
        Assert.Equal("Conflict", (await client.SendAsync(changed, budget.Token)).status);
        Assert.Equal("Succeeded", (await client.SendAsync(SessionRequest(session, "actions"), budget.Token)).status);
        Assert.Equal("Indeterminate", (await client.SendAsync(create, budget.Token)).status);
        EditorAutomationRequest count = SessionRequest(session, "query", AutomationTransportProbe.COUNT);
        EditorAutomationResponse counted = await client.SendAsync(count, budget.Token);
        Assert.Equal(1, counted.data!.Value.GetInt32());
        client.Dispose();
        using EditorAutomationClient reconnected = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        Assert.Equal("Indeterminate", (await reconnected.SendAsync(create, budget.Token)).status);
        EditorAutomationResponse afterReconnect = await reconnected.SendAsync(
            SessionRequest(session, "query", AutomationTransportProbe.COUNT),
            budget.Token
        );
        Assert.Equal(1, afterReconnect.data!.Value.GetInt32());
    }

    [Fact]
    public async Task PendingDisconnectedClientRetirementKeepsServingOtherConnections()
    {
        await using var fixture = new AutomationServerFixture(m_project, Path.Combine(m_project, "EndpointRecords"));
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient first = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        using EditorAutomationClient other = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        EditorAutomationResponse held = await first.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = AutomationHoldClientRetirementAction.ID
        }, budget.Token);
        Assert.Equal("Succeeded", held.status);
        Guid client = fixture.retirement.lastHeld;
        first.Dispose();
        await fixture.retirement.WaitForPendingAttemptsAsync(client, 2, budget.Token);
        EditorAutomationResponse servedWhilePending = await other.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "actions"
        }, budget.Token);
        Assert.Equal("Succeeded", servedWhilePending.status);
        Assert.False(fixture.retirement.IsRetired(client));
        fixture.retirement.Release(client);
        await fixture.retirement.WaitForRetiredAsync(client, budget.Token);
        EditorAutomationResponse servedAfterRetirement = await other.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "actions"
        }, budget.Token);
        Assert.Equal("Succeeded", servedAfterRetirement.status);
    }

    [Fact]
    public async Task ServerShutdownDrainsAPendingDisconnectedClientBeforeEndpointRetirement()
    {
        string discovery = Path.Combine(m_project, "PendingShutdownEndpoints");
        var fixture = new AutomationServerFixture(m_project, discovery);
        Task? shutdown = null;
        Guid client;
        try
        {
            EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using EditorAutomationClient first = await EditorAutomationClient.ConnectAsync(session, budget.Token);
            EditorAutomationResponse held = await first.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "execute",
                action = AutomationHoldClientRetirementAction.ID
            }, budget.Token);
            Assert.Equal("Succeeded", held.status);
            client = fixture.retirement.lastHeld;
            first.Dispose();
            await fixture.retirement.WaitForPendingAttemptsAsync(client, 2, budget.Token);
            shutdown = fixture.DisposeAsync().AsTask();
            await fixture.retirement.WaitForPendingAttemptsAsync(client, 4, budget.Token);
            Assert.False(shutdown.IsCompleted);
            Assert.Single(m_editorAutomationSessions.Discover(discovery));
            fixture.retirement.Release(client);
            await shutdown.WaitAsync(budget.Token);
        }
        finally
        {
            if (shutdown is null)
            {
                fixture.retirement.Release(fixture.retirement.lastHeld);
                await fixture.DisposeAsync();
            }
        }
        Assert.True(fixture.retirement.IsRetired(client));
        Assert.Empty(m_editorAutomationSessions.Discover(discovery));
    }

    [Fact]
    public async Task DisconnectedPipeRollsBackOnlyItsUncommittedEditAndRetiresItsDiscoveryRecord()
    {
        string discovery = Path.Combine(m_project, "EndpointRecords");
        EditorAutomationSession session;
        await using (var fixture = new AutomationServerFixture(m_project, discovery))
        {
            session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using EditorAutomationClient first = await EditorAutomationClient.ConnectAsync(session, budget.Token);
            using EditorAutomationClient other = await EditorAutomationClient.ConnectAsync(session, budget.Token);
            EditorAutomationResponse created = await first.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "execute",
                action = AutomationTransportProbe.CREATE
            }, budget.Token);
            Assert.Equal("Succeeded", created.status);
            JsonElement reference = created.data!.Value.GetProperty("objects")[0];
            var target = new EditorAutomationTarget
            {
                sessionID = reference.GetProperty("sessionID").GetGuid(),
                domain = reference.GetProperty("domain").GetInt32(),
                runtimeID = reference.GetProperty("runtimeID").GetInt32(),
                persistentID = reference.GetProperty("persistentID").GetGuid()
            };
            Assert.Equal(session.sessionID, target.sessionID);
            EditorAutomationResponse begun = await first.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "begin",
                name = "Interrupted probe edit"
            }, budget.Token);
            Guid operation = begun.data!.Value.GetProperty("operationID").GetGuid();
            EditorAutomationResponse pending = await first.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "execute",
                operationID = operation,
                action = AutomationTransportProbe.INCREMENT,
                targets = [target]
            }, budget.Token);
            Assert.Equal("Succeeded", pending.status);
            EditorAutomationRequest readValue = SessionRequest(session, "query", AutomationTransportProbe.COUNT) with
            {
                targets = [target]
            };
            EditorAutomationResponse beforeDisconnect = await first.SendAsync(readValue, budget.Token);
            Assert.Equal(1, beforeDisconnect.data!.Value.GetInt32());
            first.Dispose();
            EditorAutomationResponse value;
            do
            {
                value = await other.SendAsync(readValue with { requestID = Guid.NewGuid() }, budget.Token);
                if (value.data!.Value.GetInt32() != 0)
                {
                    await Task.Delay(5, budget.Token);
                }
            }
            while (value.data!.Value.GetInt32() != 0);
            EditorAutomationResponse history = await other.SendAsync(SessionRequest(session, "query", "editor/history"), budget.Token);
            Assert.Equal(1, history.data!.Value.GetProperty("undoCount").GetInt32());
        }
        Assert.Empty(m_editorAutomationSessions.Discover(discovery));
        using var reconnectBudget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<TimeoutException>(() => EditorAutomationClient.ConnectAsync(session, reconnectBudget.Token));
    }

    private void ExerciseSaturatedQueue()
    {
        string discovery = Path.Combine(m_project, "SaturatedEndpoints");
        using var resources = new LifetimeScope();
        EditorInteractionRuntime runtime = AutomationServerFixture.CreateRuntime(
            resources,
            m_project,
            new AutomationClientRetirementProbe(),
            new AutomationDeferredCompletion()
        );
        var server = new EditorAutomationServer(new EditorAutomationServerOptions
        {
            projectDirectory = m_project,
            discoveryDirectory = discovery,
            queueCapacity = 1
        }, runtime.interactions);
        try
        {
            using var pipe = new NamedPipeClientStream(".", server.session.pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            pipe.ConnectAsync(budget.Token).GetAwaiter().GetResult();
            EditorAutomationRequest action = SessionRequest(server.session, "actions");
            EditorAutomationRequest overflow = SessionRequest(server.session, "actions");
            WriteFrame(action);
            WriteFrame(overflow);
            EditorAutomationResponse rejected = ReadFrame();
            Assert.Equal(overflow.requestID, rejected.requestID);
            Assert.Equal("Unavailable", rejected.status);

            EditorAutomationRequest hello = SessionRequest(server.session, "hello");
            WriteFrame(hello);
            EditorAutomationResponse identity = ReadFrame();
            Assert.Equal(hello.requestID, identity.requestID);
            Assert.Equal("Succeeded", identity.status);
            Assert.Equal(server.session.sessionID, identity.data?.GetProperty("sessionID").GetGuid());

            WriteFrame(ResultRequest(server.session, action.requestID));
            EditorAutomationResponse queued = ReadFrame();
            Assert.Equal("Running", queued.status);
            Assert.Equal("Queued", queued.data?.GetProperty("requestState").GetString());

            WriteFrame(SessionRequest(server.session, "cancel-request") with { resultRequestID = action.requestID });
            EditorAutomationRequest barrier = SessionRequest(server.session, "actions");
            WriteFrame(barrier);
            EditorAutomationResponse stillFull = ReadFrame();
            Assert.Equal(barrier.requestID, stillFull.requestID);
            Assert.Equal("Unavailable", stillFull.status);

            Assert.Equal(1, server.Pump());
            EditorAutomationResponse canceled = ReadFrame();
            Assert.Equal(action.requestID, canceled.requestID);
            Assert.Equal("Canceled", canceled.status);

            void WriteFrame(EditorAutomationRequest request)
                => WriteFrameAsync(pipe, request, budget.Token).GetAwaiter().GetResult();

            EditorAutomationResponse ReadFrame() => ReadFrameAsync(pipe, budget.Token).GetAwaiter().GetResult();
        }
        finally
        {
            AutomationServerFixture.Retire(server.Dispose);
        }
    }

    private async Task WriteFrameAsync(
        Stream stream,
        EditorAutomationRequest request,
        CancellationToken cancellationToken
    ) {
        byte[] payload = m_editorAutomationProtocol.WriteRequest(request);
        var frame = new byte[4 + payload.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
        payload.CopyTo(frame.AsSpan(4));
        await stream.WriteAsync(frame, cancellationToken);
    }

    private async Task<EditorAutomationResponse> ReadFrameAsync(
        Stream stream,
        CancellationToken cancellationToken
    ) {
        var header = new byte[4];
        await stream.ReadExactlyAsync(header, cancellationToken);
        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        Assert.InRange(length, 1, EditorAutomationProtocol.MAX_MESSAGE_BYTES);
        var payload = new byte[length];
        await stream.ReadExactlyAsync(payload, cancellationToken);
        EditorAutomationResponse receipt = m_editorAutomationProtocol.ReadResponse(payload);
        if (receipt.artifact is not { disposition: EditorAutomationArtifactDisposition.InlineAvailable } artifact)
        {
            return receipt;
        }
        Assert.Null(artifact.base64);
        var bytes = new byte[artifact.byteCount];
        for (int offset = 0; offset < bytes.Length;)
        {
            await stream.ReadExactlyAsync(header, cancellationToken);
            int count = BinaryPrimitives.ReadInt32LittleEndian(header);
            Assert.Equal(Math.Min(256 * 1024, bytes.Length - offset), count);
            await stream.ReadExactlyAsync(bytes.AsMemory(offset, count), cancellationToken);
            offset += count;
        }
        return receipt with { artifact = artifact with { base64 = Convert.ToBase64String(bytes) } };
    }

    private static EditorAutomationRequest ResultRequest(
        EditorAutomationSession session,
        Guid requestID
    ) => new()
    {
        sessionID = session.sessionID,
        requestID = Guid.NewGuid(),
        operation = "result",
        resultRequestID = requestID
    };

    private static EditorAutomationRequest SessionRequest(
        EditorAutomationSession session,
        string operation,
        string query = ""
    ) => new()
    {
        sessionID = session.sessionID,
        requestID = Guid.NewGuid(),
        operation = operation,
        query = query
    };

    private sealed class ArtifactClock : TimeProvider
    {
        private long m_ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref m_ticks);

        internal void Advance(TimeSpan elapsed) => Interlocked.Add(ref m_ticks, elapsed.Ticks);
    }
}
