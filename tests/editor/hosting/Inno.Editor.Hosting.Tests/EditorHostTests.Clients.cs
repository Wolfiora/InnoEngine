using System;
using System.IO;
using System.Threading;
using Xunit;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Hosting.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void PendingEditRejectsForeignWritersAndCommittersButAllowsSnapshotQueries()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        using EditorActionClient owner = host.interactions.CreateClient();
        using EditorActionClient other = host.interactions.CreateClient();
        Guid operation = owner.BeginEdit("Owned scene").operationID;
        var create = new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE);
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
        Assert.NotNull(host.session.identities.Get<GameScene>(scene));
        Assert.Equal(EditorActionStatus.Running, owner.GetOperation(operation).status);
        Assert.True(owner.Cancel(operation).succeeded);
        Assert.Null(host.session.identities.Get<GameScene>(scene));
        Assert.Equal(0, host.interactions.GetHistory().transactionDepth);
        Assert.Equal(EditorActionStatus.TargetUnavailable, owner.Commit(operation).status);
        Assert.True(other.Execute(create).succeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedOrCanceledUpdateRollsBackEarlierUpdates(bool cancel)
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Incomplete scene").operationID;
        EditorActionResult created = client.Update(operation, new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        Guid scene = Assert.Single(created.objects).persistentID;
        var request = new EditorActionRequest(cancel ? SceneActionIDs.C_CREATE_GAME_OBJECT : "tests/unknown", created.objects);
        EditorActionResult rejected = client.Update(operation, request, new CancellationToken(cancel));
        Assert.Equal(cancel ? EditorActionStatus.Canceled : EditorActionStatus.NotFound, rejected.status);
        Assert.Null(host.session.identities.Get<GameScene>(scene));
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        Assert.Equal(0, host.interactions.GetHistory().transactionDepth);
        Assert.Equal(EditorActionStatus.TargetUnavailable, client.GetOperation(operation).status);
    }

    [Fact]
    public void SavingCannotPublishAnUncommittedEditingOperation()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        using EditorActionClient client = host.interactions.CreateClient();
        Assert.False(Assert.Single(host.interactions.Describe(SceneActionIDs.C_SAVE)).transactional);
        Assert.True(Assert.Single(host.interactions.Describe(SceneActionIDs.C_CREATE_SCENE)).transactional);
        Guid operation = client.BeginEdit("Unsaved scene").operationID;
        EditorActionResult created = client.Update(operation, new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        EditorActionResult rejected = client.Update(operation, new EditorActionRequest(SceneActionIDs.C_SAVE));
        Assert.Equal(EditorActionStatus.Unavailable, rejected.status);
        Assert.Null(host.session.identities.Get<GameScene>(Assert.Single(created.objects).persistentID));
        Assert.Empty(Directory.GetFiles(Path.Combine(m_project, "Assets"), "*.iscene"));
    }

    [Fact]
    public void DisconnectAndHostRetirementCancelUncommittedEditing()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Disconnected scene").operationID;
        EditorActionResult created = client.Update(operation, new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        client.Dispose();
        client.Dispose();
        Assert.Null(host.session.identities.Get<GameScene>(Assert.Single(created.objects).persistentID));
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        Assert.Throws<ObjectDisposedException>(() => client.BeginEdit("Already closed"));
        EditorActionClient last = host.interactions.CreateClient();
        Guid pending = last.BeginEdit("Host retirement").operationID;
        Assert.True(last.Update(pending, new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE)).succeeded);
        host.Dispose();
        last.Dispose();
        using EditorHost reopened = EditorHost.Open(CreateOptions());
        Assert.Empty(reopened.session.scenes.loadedScenes);
    }
}
