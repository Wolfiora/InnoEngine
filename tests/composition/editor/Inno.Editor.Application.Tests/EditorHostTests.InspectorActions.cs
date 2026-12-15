using System;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ObjectHeaderActionsApplyToExplicitTargetsAndUndoAsOneEdit()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject first = host.CreateObject(scene);
        GameObject second = host.CreateObject(scene);
        GameObject unrelated = host.CreateObject(scene);
        string originalTag = first.tag;
        int historyCount = host.interactions.GetHistory().undoCount;
        host.interactions.SetSelection(unrelated);
        EditorObjectReference[] targets = [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)];
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Configure selected objects").operationID;
        foreach ((string action, object value) in new (string, object)[]
        {
            (SceneActionIDs.SET_ENABLED, false),
            (SceneActionIDs.SET_OBJECT_TAG, "Enemy"),
            (SceneActionIDs.SET_OBJECT_LAYER, 3)
        }) {
            EditorActionResult result = client.Update(operation, host.interactions.CreateRequest(action, value, targets));
            Assert.True(result.succeeded, result.message);
        }
        Assert.True(client.Commit(operation).succeeded);
        Assert.False(first.activeSelf);
        Assert.False(second.activeSelf);
        Assert.Equal("Enemy", first.tag);
        Assert.Equal("Enemy", second.tag);
        Assert.Equal(3, first.layer.index);
        Assert.Equal(3, second.layer.index);
        Assert.True(unrelated.activeSelf);
        Assert.Equal(originalTag, unrelated.tag);
        Assert.Equal(historyCount + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.True(first.activeSelf);
        Assert.True(second.activeSelf);
        Assert.Equal(originalTag, first.tag);
        Assert.Equal(0, first.layer.index);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.Equal("Enemy", second.tag);
        Assert.Equal(3, second.layer.index);
        EditorActionRequest invalid = host.interactions.CreateRequest(SceneActionIDs.SET_OBJECT_LAYER, 32, targets);
        EditorActionResult rejected = host.interactions.Execute(invalid);
        Assert.Equal(EditorActionStatus.Rejected, rejected.status);
        Assert.Equal("The layer index is out of range.", rejected.message);
        Assert.Equal(3, first.layer.index);
        Assert.Equal(historyCount + 1, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void ComponentBatchResetRemovalAndAttachmentReorderingUseSharedHistory()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject owner = host.CreateObject(scene);
        GameObject other = host.CreateObject(scene);
        ActionWorkflowComponent first = host.AddElement<ActionWorkflowComponent>(owner, SceneActionIDs.ADD_COMPONENT);
        ActionWorkflowComponent second = host.AddElement<ActionWorkflowComponent>(other, SceneActionIDs.ADD_COMPONENT);
        first.amount = 12;
        second.amount = 34;
        EditorObjectReference[] targets = [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)];
        int historyCount = host.interactions.GetHistory().undoCount;
        EditorActionResult reset = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.RESET_COMPONENT, targets));
        Assert.True(reset.succeeded, reset.message);
        Assert.Equal(0, first.amount);
        Assert.Equal(0, second.amount);
        Assert.Equal(historyCount + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(12, first.amount);
        Assert.Equal(34, second.amount);
        EditorActionRequest reorder = host.interactions.CreateRequest(SceneActionIDs.SET_COMPONENT_INDEX, 0, [targets[1]]);
        Assert.True(host.interactions.Execute(reorder).succeeded);
        Assert.Equal(0, other.GetComponentIndex(second));
        Assert.Equal(1, owner.GetComponentIndex(first));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(1, other.GetComponentIndex(second));
        EditorActionResult removed = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.REMOVE_COMPONENT, targets));
        Assert.True(removed.succeeded, removed.message);
        Assert.Null(host.identities.Get<GameComponent>(targets[0].persistentID));
        Assert.Null(host.identities.Get<GameComponent>(targets[1].persistentID));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(12, host.identities.Get<ActionWorkflowComponent>(targets[0].persistentID)!.amount);
        Assert.Equal(34, host.identities.Get<ActionWorkflowComponent>(targets[1].persistentID)!.amount);
    }

    [Fact]
    public void SystemReorderingResolvesItsSceneWithoutAmbientSelection()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameSystem first = host.AddElement<ActionWorkflowSystem>(scene, SceneActionIDs.ADD_SYSTEM);
        GameSystem second = host.AddElement<OtherActionWorkflowSystem>(scene, SceneActionIDs.ADD_SYSTEM);
        EditorActionRequest reorder = host.interactions.CreateRequest(
            SceneActionIDs.SET_SYSTEM_INDEX,
            0,
            [EditorObjectReference.Capture(second)]
        );
        EditorActionResult result = host.interactions.Execute(reorder);
        Assert.True(result.succeeded, result.message);
        Assert.Equal(0, scene.GetSystemIndex(second));
        Assert.Equal(1, scene.GetSystemIndex(first));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(0, scene.GetSystemIndex(first));
        Assert.Equal(1, scene.GetSystemIndex(second));
    }
}
