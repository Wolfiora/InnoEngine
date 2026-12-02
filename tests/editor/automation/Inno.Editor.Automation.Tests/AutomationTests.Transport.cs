using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Scene;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    [Fact]
    public async Task SelectedHostModuleOwnsEndpointAdmissionAndRetirement()
    {
        string discovery = Path.Combine(m_project, "HostedEndpoints");
        await using (var fixture = new AutomationServerFixture(() => Open(discovery), discovery, hosted: true))
        {
            EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
            using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using EditorAutomationClient client = await EditorAutomationClient.ConnectAsync(session, budget.Token);
            EditorAutomationResponse actions = await client.SendAsync(SessionRequest(session, "actions"), budget.Token);
            Assert.Equal("Succeeded", actions.status);
            Assert.NotEqual(0, actions.data!.Value.GetArrayLength());
        }
        Assert.Empty(EditorAutomationSessions.Discover(discovery));
        using EditorHost reopened = Open();
        Assert.Empty(EditorAutomationSessions.Discover(discovery));
    }

    [Fact]
    public async Task DeferredActionReportsRunningUntilALaterFrameDeliversItsRetainedOutcome()
    {
        string discovery = Path.Combine(m_project, "DeferredEndpoints");
        await using var fixture = new AutomationServerFixture(Open, discovery);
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
        await using var fixture = new AutomationServerFixture(Open, discovery);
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
        Assert.Equal(AutomationLargeArtifactAction.C_BYTE_COUNT, Assert.IsType<EditorAutomationArtifact>(saved.artifact).byteCount);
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
        await using var fixture = new AutomationServerFixture(Open, discovery);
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
        Assert.Equal(AutomationMissingArtifactPayloadAction.C_BYTE_COUNT, response.artifact!.byteCount);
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
        await using var fixture = new AutomationServerFixture(Open, discovery);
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
        await using var fixture = new AutomationServerFixture(Open, discovery);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(90));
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
        await Task.Delay(TimeSpan.FromSeconds(61), budget.Token);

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
        await using var fixture = new AutomationServerFixture(Open, discovery);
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

        const int C_CONNECTION_BYTES = 16 * 1024 * 1024;
        Guid firstRequestID = Guid.Empty;
        EditorAutomationResponse? firstResponse = null;
        EditorAutomationArtifact? firstArtifact = null;
        for (int index = 0; index < C_CONNECTION_BYTES / AutomationRetainableArtifactAction.C_BYTE_COUNT; index++)
        {
            Guid requestID = Guid.NewGuid();
            EditorAutomationResponse response = await owner.SendAsync(request with { requestID = requestID }, budget.Token);
            Assert.Equal("Succeeded", response.status);
            EditorAutomationArtifact artifact = Assert.IsType<EditorAutomationArtifact>(response.artifact);
            Assert.Equal(AutomationRetainableArtifactAction.C_BYTE_COUNT, artifact.byteCount);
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
        Assert.Equal(AutomationRetainableArtifactAction.C_BYTE_COUNT, metadata.byteCount);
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
    public async Task LocalTransportReplaysCommittedResultsAndNeverReexecutesEvictedRequests()
    {
        string discovery = Path.Combine(m_project, "EndpointRecords");
        await using var fixture = new AutomationServerFixture(Open, discovery, cacheBytes: 1024);
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(session.sessionID, Assert.Single(EditorAutomationSessions.Discover(discovery)).sessionID);
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient client = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        var create = new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = SceneActionIDs.C_CREATE_SCENE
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
        EditorAutomationResponse scenes = await client.SendAsync(SessionRequest(session, "query", "scene/scenes"), budget.Token);
        Assert.Equal(1, scenes.data!.Value.GetArrayLength());
        client.Dispose();
        using EditorAutomationClient reconnected = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        Assert.Equal("Indeterminate", (await reconnected.SendAsync(create, budget.Token)).status);
        EditorAutomationResponse afterReconnect = await reconnected.SendAsync(
            SessionRequest(session, "query", "scene/scenes"),
            budget.Token
        );
        Assert.Equal(1, afterReconnect.data!.Value.GetArrayLength());
    }

    [Fact]
    public async Task PendingDisconnectedClientRetirementKeepsServingOtherConnections()
    {
        await using var fixture = new AutomationServerFixture(Open, Path.Combine(m_project, "EndpointRecords"));
        EditorAutomationSession session = await fixture.ready.WaitAsync(TimeSpan.FromSeconds(15));
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using EditorAutomationClient first = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        using EditorAutomationClient other = await EditorAutomationClient.ConnectAsync(session, budget.Token);
        EditorAutomationResponse held = await first.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "execute",
            action = AutomationHoldClientRetirementAction.C_ID
        }, budget.Token);
        Assert.Equal("Succeeded", held.status);
        Guid client = AutomationClientRetirementProbe.lastHeld;
        first.Dispose();
        await AutomationClientRetirementProbe.WaitForPendingAttemptsAsync(client, 2, budget.Token);
        EditorAutomationResponse servedWhilePending = await other.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "actions"
        }, budget.Token);
        Assert.Equal("Succeeded", servedWhilePending.status);
        Assert.False(AutomationClientRetirementProbe.IsRetired(client));
        AutomationClientRetirementProbe.Release(client);
        await AutomationClientRetirementProbe.WaitForRetiredAsync(client, budget.Token);
        EditorAutomationResponse servedAfterRetirement = await other.SendAsync(new EditorAutomationRequest
        {
            sessionID = session.sessionID,
            requestID = Guid.NewGuid(),
            operation = "actions"
        }, budget.Token);
        Assert.Equal("Succeeded", servedAfterRetirement.status);
    }

    [Fact]
    public async Task HostShutdownDrainsAPendingDisconnectedClientBeforeEndpointRetirement()
    {
        string discovery = Path.Combine(m_project, "PendingShutdownEndpoints");
        var fixture = new AutomationServerFixture(() => Open(discovery), discovery, hosted: true);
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
                action = AutomationHoldClientRetirementAction.C_ID
            }, budget.Token);
            Assert.Equal("Succeeded", held.status);
            client = AutomationClientRetirementProbe.lastHeld;
            first.Dispose();
            await AutomationClientRetirementProbe.WaitForPendingAttemptsAsync(client, 2, budget.Token);
            shutdown = fixture.DisposeAsync().AsTask();
            await AutomationClientRetirementProbe.WaitForPendingAttemptsAsync(client, 4, budget.Token);
            Assert.False(shutdown.IsCompleted);
            Assert.Single(EditorAutomationSessions.Discover(discovery));
            AutomationClientRetirementProbe.Release(client);
            await shutdown.WaitAsync(budget.Token);
        }
        finally
        {
            if (shutdown is null)
            {
                AutomationClientRetirementProbe.Release(AutomationClientRetirementProbe.lastHeld);
                await fixture.DisposeAsync();
            }
        }
        Assert.True(AutomationClientRetirementProbe.IsRetired(client));
        Assert.Empty(EditorAutomationSessions.Discover(discovery));
    }

    [Fact]
    public async Task DisconnectedPipeRollsBackOnlyItsUncommittedEditAndRetiresItsDiscoveryRecord()
    {
        string discovery = Path.Combine(m_project, "EndpointRecords");
        EditorAutomationSession session;
        await using (var fixture = new AutomationServerFixture(Open, discovery))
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
                action = SceneActionIDs.C_CREATE_SCENE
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
                name = "Interrupted creation"
            }, budget.Token);
            Guid operation = begun.data!.Value.GetProperty("operationID").GetGuid();
            EditorAutomationResponse pending = await first.SendAsync(new EditorAutomationRequest
            {
                sessionID = session.sessionID,
                requestID = Guid.NewGuid(),
                operation = "execute",
                operationID = operation,
                action = SceneActionIDs.C_CREATE_GAME_OBJECT,
                targets = [target]
            }, budget.Token);
            Assert.Equal("Succeeded", pending.status);
            first.Dispose();
            EditorAutomationResponse objects;
            do
            {
                objects = await other.SendAsync(new EditorAutomationRequest
                {
                    sessionID = session.sessionID,
                    requestID = Guid.NewGuid(),
                    operation = "query",
                    query = "scene/objects",
                    targets = [target]
                }, budget.Token);
                if (objects.data!.Value.GetArrayLength() != 0)
                {
                    await Task.Delay(5, budget.Token);
                }
            }
            while (objects.data!.Value.GetArrayLength() != 0);
            EditorAutomationResponse history = await other.SendAsync(SessionRequest(session, "query", "editor/history"), budget.Token);
            Assert.Equal(1, history.data!.Value.GetProperty("undoCount").GetInt32());
        }
        Assert.Empty(EditorAutomationSessions.Discover(discovery));
        using var reconnectBudget = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<TimeoutException>(() => EditorAutomationClient.ConnectAsync(session, reconnectBudget.Token));
    }

    private void ExerciseSaturatedQueue()
    {
        string discovery = Path.Combine(m_project, "SaturatedEndpoints");
        using EditorHost host = Open();
        var server = new EditorAutomationServer(new EditorAutomationServerOptions
        {
            projectDirectory = host.project.projectDirectory,
            discoveryDirectory = discovery,
            queueCapacity = 1
        }, host.interactions);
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
            {
                byte[] payload = EditorAutomationProtocol.WriteRequest(request);
                var frame = new byte[4 + payload.Length];
                BinaryPrimitives.WriteInt32LittleEndian(frame, payload.Length);
                payload.CopyTo(frame.AsSpan(4));
                pipe.WriteAsync(frame, budget.Token).AsTask().GetAwaiter().GetResult();
            }

            EditorAutomationResponse ReadFrame()
            {
                var header = new byte[4];
                pipe.ReadExactlyAsync(header, budget.Token).AsTask().GetAwaiter().GetResult();
                var payload = new byte[BinaryPrimitives.ReadInt32LittleEndian(header)];
                pipe.ReadExactlyAsync(payload, budget.Token).AsTask().GetAwaiter().GetResult();
                return EditorAutomationProtocol.ReadResponse(payload);
            }
        }
        finally
        {
            AutomationServerFixture.Retire(server.Dispose);
        }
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
}
