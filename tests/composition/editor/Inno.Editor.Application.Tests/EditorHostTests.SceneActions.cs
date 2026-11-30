using System;
using System.IO;
using System.Linq;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void SceneAssetDiscoverySuppliesAFreshOpenTargetAfterProjectRestart()
    {
        Guid assetID;
        Guid typeID;
        EditorObjectReference retiredTarget;
        using (EditorHost first = EditorHost.Open(CreateOptions()))
        {
            Assert.True(first.interactions.Execute(new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE)).succeeded);
            Assert.True(first.interactions.Execute(new EditorActionRequest(SceneActionIDs.C_SAVE)).succeeded);
            Assert.True(first.interactions.TryGetModule(out SceneQueries? queries));
            SceneAssetSnapshot asset = Assert.Single(queries!.GetAssets().Where(value => value.target.HasValue));
            assetID = asset.persistentID;
            typeID = asset.typeID;
            retiredTarget = asset.target!.Value;
        }

        using EditorHost reopened = EditorHost.Open(CreateOptions());
        Assert.True(reopened.interactions.TryGetModule(out SceneQueries? discovered));
        Assert.Empty(discovered!.GetScenes());
        SceneAssetSnapshot sameAsset = Assert.Single(
            discovered.GetAssets().Where(value => value.persistentID == assetID && value.typeID == typeID)
        );
        EditorObjectReference target = sameAsset.target!.Value;
        Assert.NotEqual(retiredTarget.runtimeIdentity, target.runtimeIdentity);
        Assert.False(
            reopened.interactions.Execute(
                new EditorActionRequest(SceneActionIDs.C_LOAD_SCENE_ASSET, [retiredTarget])
            ).succeeded
        );
        EditorActionResult opened = reopened.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.C_LOAD_SCENE_ASSET, [target])
        );
        Assert.True(opened.succeeded, opened.message);
        Assert.Single(discovered.GetScenes());
    }

    [Fact]
    public void SharedSceneActionsSaveCloseAndReopenWithoutAPanelOrAmbientSelection()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        IEditorActions actions = host.interactions;
        EditorActionResult created = actions.Execute(new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        EditorObjectReference scene = Assert.Single(created.objects);
        EditorActionResult child = actions.Execute(new EditorActionRequest(SceneActionIDs.C_CREATE_GAME_OBJECT, [scene]));
        Assert.True(child.succeeded, child.message);
        Guid objectID = Assert.Single(child.objects).persistentID;
        EditorActionRequest rename = actions.CreateRequest(SceneActionIDs.C_RENAME, "Persisted Object", child.objects);
        Assert.True(actions.Execute(rename).succeeded);
        EditorActionResult saved = actions.Execute(new EditorActionRequest(SceneActionIDs.C_SAVE));
        Assert.True(saved.succeeded, saved.message);
        string path = Assert.Single(Directory.GetFiles(Path.Combine(m_project, "Assets"), "*.iscene"));
        Assert.True(host.project.assets.TryGetFileSystemEntry(AssetPath.Project(Path.GetFileName(path)), out AssetFileEntry entry));
        EditorActionResult closed = actions.Execute(new EditorActionRequest(SceneActionIDs.C_UNLOAD_SCENE, [scene]));
        Assert.True(closed.succeeded, closed.message);
        Assert.Null(host.session.identities.Get<GameObject>(objectID));
        var load = new EditorActionRequest(SceneActionIDs.C_LOAD_SCENE_ASSET, [EditorObjectReference.Capture(entry)]);
        EditorActionResult opened = actions.Execute(load);
        Assert.True(opened.succeeded, opened.message);
        EditorObjectReference reopened = Assert.Single(opened.objects);
        Assert.Equal(scene.persistentID, reopened.persistentID);
        Assert.NotEqual(scene.runtimeIdentity, reopened.runtimeIdentity);
        GameScene restored = Assert.IsType<GameScene>(host.session.identities.Get<GameScene>(reopened.persistentID));
        GameObject restoredObject = Assert.Single(restored.GetObjects());
        Assert.Equal("Persisted Object", restoredObject.name);
        Assert.Equal(objectID, restoredObject.identity.persistentID);
        Assert.Same(restoredObject, host.session.identities.Get<GameObject>(objectID));
        Assert.Null(host.interactions.selection.selectedTarget);
    }

    [Fact]
    public void DeferredArgumentsAreCopiedBeforeTheCallerChangesThem()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        GameObject owner = edits!.CreateGameObject(scene);
        ActionWorkflowComponent component = (ActionWorkflowComponent)edits.AddComponent(owner, typeof(ActionWorkflowComponent));
        ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(component, nameof(component.amount), 37);
        host.interactions.For("tests/scene", component).Enqueue(SceneActionIDs.C_SET_PROPERTY, assignment);
        Array.Fill<byte>(assignment.data, 0);
        assignment.property = "not-a-property";
        host.Update(0);
        Assert.Equal(37, component.amount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(0, component.amount);
    }

    [Fact]
    public void CompletedActionObserversCannotTurnSuccessfulEditsIntoFailures()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        using EventHub events = host.interactions.events.CreateHub();
        EditorActionCompletedEvent? observed = null;
        events.Listen<EditorActionCompletedEvent>(completed =>
        {
            observed = completed;
            throw new InvalidOperationException("Rejected UI observer");
        });
        EditorActionResult result = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE));
        Assert.True(result.succeeded, result.message);
        Assert.NotNull(observed);
        Assert.False(observed.isPresentation);
        Assert.NotNull(host.session.identities.Get<GameScene>(Assert.Single(result.objects).persistentID));
        EditorActionResult presented = host.interactions.For("tests/presentation", null).Execute(SceneActionIDs.C_CREATE_SCENE);
        Assert.True(presented.succeeded, presented.message);
        Assert.True(observed.isPresentation);
    }

    [Fact]
    public void DeferredSelectionRejectsTheWholeRequestWhenOneTargetDisappears()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        GameObject first = edits!.CreateGameObject(scene);
        GameObject second = edits.CreateGameObject(scene);
        host.interactions.SetSelection([first, second], first);
        host.interactions.ForSelection("tests/scene", first).Enqueue(SceneActionIDs.C_DELETE_GAME_OBJECT);
        var request = new EditorActionRequest(SceneActionIDs.C_DELETE_GAME_OBJECT, [EditorObjectReference.Capture(second)]);
        EditorActionResult removed = host.interactions.Execute(request);
        Assert.True(removed.succeeded, removed.message);
        host.Update(0);
        Assert.False(first.isDestroyed);
        Assert.True(second.isDestroyed);
    }

    [Fact]
    public void HeadlessSceneActionsCreateComponentsAndPropertiesInOneReversibleTransaction()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        IEditorActions actions = host.interactions;
        EditorActionResult sceneResult = actions.Execute( new EditorActionRequest(SceneActionIDs.C_CREATE_SCENE));
        Assert.True(sceneResult.succeeded, sceneResult.message);
        EditorObjectReference scene = Assert.Single(sceneResult.objects);
        int historyCount = host.interactions.GetHistory().undoCount;
        EditorObjectReference created;
        EditorObjectReference component;
        using (EditorActionClient client = actions.CreateClient())
        {
            EditorActionResult pending = client.BeginEdit("Create configured object");
            Assert.Equal(EditorActionStatus.Running, pending.status);
            Guid operation = pending.operationID;
            EditorActionResult objectResult = client.Update(
                operation,
                new EditorActionRequest(SceneActionIDs.C_CREATE_GAME_OBJECT, [scene])
            );
            Assert.True(objectResult.succeeded, objectResult.message);
            created = Assert.Single(objectResult.objects);
            var type = new TypeRef(new Guid("c6b77335-ec60-4317-9a6a-d6556746a7a3"));
            EditorActionResult componentResult = client.Update(
                operation,
                actions.CreateRequest(SceneActionIDs.C_ADD_COMPONENT, type, [created])
            );
            Assert.True(componentResult.succeeded, componentResult.message);
            component = Assert.Single(componentResult.objects);
            ActionWorkflowComponent live = host.session.identities.Get<ActionWorkflowComponent>(component.persistentID)!;
            ScenePropertyAssignment amount = edits!.CreatePropertyAssignment(live, nameof(live.amount), 42);
            Assert.True(client.Update(operation, actions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, amount, [component])).succeeded);
            GameObject owner = host.session.identities.Get<GameObject>(created.persistentID)!;
            ScenePropertyAssignment link = edits.CreatePropertyAssignment(live, nameof(live.linked), owner);
            Assert.True(client.Update(operation, actions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, link, [component])).succeeded);
            Assert.True(client.Commit(operation).succeeded);
        }
        Assert.Equal(historyCount + 1, host.interactions.GetHistory().undoCount);
        Assert.True(actions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Null(host.session.identities.Get<GameObject>(created.persistentID));
        Assert.Null(host.session.identities.Get<ActionWorkflowComponent>(component.persistentID));
        Assert.True(actions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        GameObject restored = host.session.identities.Get<GameObject>(created.persistentID)!;
        ActionWorkflowComponent restoredComponent = host.session.identities.Get<ActionWorkflowComponent>(component.persistentID)!;
        Assert.NotNull(restored);
        Assert.Equal(42, restoredComponent.amount);
        Assert.Same(restored, restoredComponent.linked);
        Assert.Same(restored, restoredComponent.gameObject);
        Assert.Equal(historyCount + 1, host.interactions.GetHistory().undoCount);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => (
            assembly.GetName().Name!.Contains("ImGui", StringComparison.Ordinal)
            || assembly.GetName().Name!.StartsWith("Inno.Editor.Panel.", StringComparison.Ordinal)
        ));
    }

    [Fact]
    public void InvalidPropertyAssignmentCannotCommitAPartialCreationBatch()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        int historyCount = host.interactions.GetHistory().undoCount;
        Guid createdID;
        using (EditorHistoryTransaction transaction = host.interactions.history.BeginTransaction("Rejected creation"))
        {
            var creation = new EditorActionRequest(SceneActionIDs.C_CREATE_GAME_OBJECT, [EditorObjectReference.Capture(scene)]);
            EditorActionResult result = host.interactions.Execute(creation);
            Assert.True(result.succeeded, result.message);
            EditorObjectReference created = Assert.Single(result.objects);
            createdID = created.persistentID;
            EditorActionRequest addition = host.interactions.CreateRequest(
                SceneActionIDs.C_ADD_COMPONENT,
                new TypeRef(new Guid("c6b77335-ec60-4317-9a6a-d6556746a7a3")),
                [created]
            );
            EditorActionResult componentResult = host.interactions.Execute(addition);
            Assert.True(componentResult.succeeded, componentResult.message);
            EditorObjectReference component = Assert.Single(componentResult.objects);
            ActionWorkflowComponent live = host.session.identities.Get<ActionWorkflowComponent>(component.persistentID)!;
            Assert.Throws<InvalidOperationException>(() => edits!.CreatePropertyAssignment(live, nameof(live.locked), 3));
            Assert.Throws<ArgumentOutOfRangeException>(() => edits!.CreatePropertyAssignment(live, nameof(live.amount), 101));
            ScenePropertyAssignment invalid = edits!.CreatePropertyAssignment(live, nameof(live.amount), 4);
            invalid.data = invalid.data[..(invalid.data.Length / 2)];
            EditorActionRequest assignment = host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, invalid, [component]);
            EditorActionResult rejected = host.interactions.Execute(assignment);
            Assert.False(rejected.succeeded);
            Assert.Equal(0, live.amount);
            Assert.True(transaction.Rollback().succeeded);
        }
        Assert.Null(host.session.identities.Get<GameObject>(createdID));
        Assert.Equal(historyCount, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void DeferredSelectionRequestsKeepTheirOriginalTargets()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        GameObject first = edits!.CreateGameObject(scene);
        GameObject second = edits.CreateGameObject(scene);
        GameObject unrelated = edits.CreateGameObject(scene);
        host.interactions.SetSelection([first, second], first);
        host.interactions.ForSelection("tests/scene", first).Enqueue(SceneActionIDs.C_DELETE_GAME_OBJECT);
        host.interactions.SetSelection(unrelated);
        host.Update(0);
        Assert.True(first.isDestroyed);
        Assert.True(second.isDestroyed);
        Assert.False(unrelated.isDestroyed);
        Assert.Equal(unrelated.identity.persistentID, Assert.Single(host.interactions.GetSelection().references).persistentID);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.NotNull(host.session.identities.Get<GameObject>(first.identity.persistentID));
        Assert.NotNull(host.session.identities.Get<GameObject>(second.identity.persistentID));
    }
}
