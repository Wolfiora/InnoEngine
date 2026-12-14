using System;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ClientRetirementRetainsOwnershipUntilFeatureCleanupFinishes()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        using EditorActionClient client = host.interactions.CreateClient();
        using EditorActionClient other = host.interactions.CreateClient();
        using EventHub events = host.interactions.events.CreateHub();
        int attempts = 0;
        events.Listen<EditorActionClientRetiringEvent>(message =>
        {
            if (message.clientID != client.id)
            {
                return;
            }
            Assert.Equal(EditorActionStatus.Conflict, other.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE)).status);
            attempts++;
            if (attempts == 1)
            {
                throw new RetirementPendingException("Feature work is still draining.");
            }
        });
        Assert.Throws<RetirementPendingException>(client.Dispose);
        Assert.Throws<ObjectDisposedException>(() => client.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE)));
        client.Dispose();
        Assert.Equal(2, attempts);
        client.Dispose();
        Assert.True(other.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE)).succeeded);
    }

    [Fact]
    public void PendingEditRejectsForeignWritersAndCommittersButAllowsSnapshotQueries()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        using EditorActionClient owner = host.interactions.CreateClient();
        using EditorActionClient other = host.interactions.CreateClient();
        Guid operation = owner.BeginEdit("Owned scene").operationID;
        var create = new EditorActionRequest(SceneActionIDs.CREATE_SCENE);
        EditorActionResult created = owner.Update(operation, create);
        Assert.True(created.succeeded, created.message);
        Guid scene = Assert.Single(created.objects).persistentID;
        Assert.Equal(1, host.interactions.GetHistory().transactionDepth);
        Assert.Equal(EditorActionStatus.Conflict, other.Update(operation, create).status);
        Assert.Equal(EditorActionStatus.Conflict, other.Commit(operation).status);
        Assert.Equal(EditorActionStatus.Conflict, other.Cancel(operation).status);
        Assert.Equal(EditorActionStatus.Conflict, other.Execute(create).status);
        Assert.Equal(EditorActionStatus.Conflict, owner.Execute(create).status);
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(create).status);
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Query(create).status);
        Assert.NotNull(host.identities.Get<GameScene>(scene));
        Assert.Equal(EditorActionStatus.Running, owner.GetOperation(operation).status);
        Assert.True(owner.Cancel(operation).succeeded);
        Assert.Null(host.identities.Get<GameScene>(scene));
        Assert.Equal(0, host.interactions.GetHistory().transactionDepth);
        Assert.Equal(EditorActionStatus.TargetUnavailable, owner.Commit(operation).status);
        Assert.True(other.Execute(create).succeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedOrCanceledUpdateRollsBackEarlierUpdates(bool cancel)
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Incomplete scene").operationID;
        EditorActionResult created = client.Update(operation, new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        Guid scene = Assert.Single(created.objects).persistentID;
        var request = new EditorActionRequest(cancel ? SceneActionIDs.CREATE_GAME_OBJECT : "tests/unknown", created.objects);
        EditorActionResult rejected = client.Update(operation, request, new CancellationToken(cancel));
        Assert.Equal(cancel ? EditorActionStatus.Canceled : EditorActionStatus.NotFound, rejected.status);
        Assert.Null(host.identities.Get<GameScene>(scene));
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        Assert.Equal(0, host.interactions.GetHistory().transactionDepth);
        Assert.Equal(EditorActionStatus.TargetUnavailable, client.GetOperation(operation).status);
    }

    [Fact]
    public void DisconnectAndHostRetirementCancelUncommittedEditing()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Disconnected scene").operationID;
        EditorActionResult created = client.Update(operation, new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        client.Dispose();
        client.Dispose();
        Assert.Null(host.identities.Get<GameScene>(Assert.Single(created.objects).persistentID));
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        Assert.Throws<ObjectDisposedException>(() => client.BeginEdit("Already closed"));
        EditorActionClient last = host.interactions.CreateClient();
        Guid pending = last.BeginEdit("Host retirement").operationID;
        Assert.True(last.Update(pending, new EditorActionRequest(SceneActionIDs.CREATE_SCENE)).succeeded);
        host.Dispose();
        last.Dispose();
        using InteractionFixture reopened = OpenInteractions(CreateOptions());
        Assert.Empty(reopened.scenes.loadedScenes);
    }
}
