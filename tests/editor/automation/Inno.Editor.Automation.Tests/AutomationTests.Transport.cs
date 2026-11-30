using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Editor.Hosting;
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
        while (running.status == "NotFound" && !outcome.IsCompleted);
        Assert.Equal("Running", running.status);
        Assert.False(outcome.IsCompleted);
        Assert.Equal("Succeeded", (await outcome).status);
        Assert.Equal("Succeeded", (await observer.SendAsync(ResultRequest(session, deferred.requestID), budget.Token)).status);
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
                domain = reference.GetProperty("runtimeIdentity").GetProperty("domainID").GetProperty("value").GetInt32(),
                runtimeID = reference.GetProperty("runtimeIdentity").GetProperty("runtimeID").GetInt32(),
                persistentID = reference.GetProperty("persistentID").GetGuid()
            };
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
