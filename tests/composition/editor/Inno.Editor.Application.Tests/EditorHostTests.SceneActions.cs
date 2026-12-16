using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Editor.Settings;
using Inno.Extensibility.Types;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void SceneAssetOpenRejectsAnEntryRemovedFromTheCurrentCatalog()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionResult created = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        EditorObjectReference scene = Assert.Single(created.objects);
        Assert.True(host.interactions.Execute(new EditorActionRequest(SceneActionIDs.SAVE)).succeeded);
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        SceneAssetSnapshot asset = Assert.Single(queries!.GetAssets().Where(value => value.openTarget.HasValue));
        EditorObjectReference target = asset.openTarget!.Value;
        Assert.True(host.interactions.Execute(new EditorActionRequest(SceneActionIDs.UNLOAD_SCENE, [scene])).succeeded);
        Assert.Empty(queries.GetScenes());

        File.Delete(Path.Combine(m_project, "Assets", asset.path));
        host.project.assets.Rescan();

        Assert.DoesNotContain(queries.GetAssets(), value => value.persistentID == asset.persistentID);
        Assert.False(
            host.interactions.Execute(new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [target])).succeeded
        );
        Assert.Empty(queries.GetScenes());
    }

    [Fact]
    public void SharedSceneActionsSaveCloseAndReopenWithoutAPanelOrAmbientSelection()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        IEditorActions actions = host.interactions;
        EditorActionResult created = actions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        Assert.True(created.succeeded, created.message);
        EditorObjectReference scene = Assert.Single(created.objects);
        EditorActionResult child = actions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [scene]));
        Assert.True(child.succeeded, child.message);
        Guid objectID = Assert.Single(child.objects).persistentID;
        EditorActionRequest rename = actions.CreateRequest(SceneActionIDs.RENAME, "Persisted Object", child.objects);
        Assert.True(actions.Execute(rename).succeeded);
        int undoCount = host.interactions.GetHistory().undoCount;
        EditorActionResult saved = actions.Execute(new EditorActionRequest(SceneActionIDs.SAVE));
        Assert.True(saved.succeeded, saved.message);
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
        string path = Assert.Single(Directory.GetFiles(Path.Combine(m_project, "Assets"), "*.iscene"));
        Assert.True(host.project.assets.TryGetFileSystemEntry(AssetPath.Project(Path.GetFileName(path)), out AssetFileEntry entry));
        EditorActionResult closed = actions.Execute(new EditorActionRequest(SceneActionIDs.UNLOAD_SCENE, [scene]));
        Assert.True(closed.succeeded, closed.message);
        Assert.Null(host.identities.Get<GameObject>(objectID));
        var load = new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [EditorObjectReference.Capture(entry)]);
        Assert.True(actions.Query(load).canExecute);
        int undoCountBeforeLoad = host.interactions.GetHistory().undoCount;
        EditorActionResult opened = actions.Execute(load);
        Assert.True(opened.succeeded, opened.message);
        Assert.Equal(undoCountBeforeLoad, host.interactions.GetHistory().undoCount);
        EditorObjectReference reopened = Assert.Single(opened.objects);
        Assert.Equal(scene.persistentID, reopened.persistentID);
        Assert.NotEqual(scene.runtimeIdentity, reopened.runtimeIdentity);
        GameScene restored = Assert.IsType<GameScene>(host.identities.Get<GameScene>(reopened.persistentID));
        GameObject restoredObject = Assert.Single(restored.GetObjects());
        Assert.Equal("Persisted Object", restoredObject.name);
        Assert.Equal(objectID, restoredObject.identity.persistentID);
        Assert.Same(restoredObject, host.identities.Get<GameObject>(objectID));
        Assert.Null(host.interactions.selection.selectedTarget);
    }

    [Fact]
    public void GlobalSaveReportsDocumentAndSceneFailuresWithoutRollingBackCompletedSaves()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        IEditorActions actions = host.interactions;
        var createScene = new EditorActionRequest(SceneActionIDs.CREATE_SCENE);
        var save = new EditorActionRequest(SceneActionIDs.SAVE);
        EditorObjectReference first = Assert.Single(actions.Execute(createScene).objects);
        EditorObjectReference blocked = Assert.Single(actions.Execute(createScene).objects);
        EditorObjectReference last = Assert.Single(actions.Execute(createScene).objects);
        Assert.True(actions.Execute(actions.CreateRequest(SceneActionIDs.RENAME, "First", [first])).succeeded);
        Assert.True(actions.Execute(actions.CreateRequest(SceneActionIDs.RENAME, "Blocked", [blocked])).succeeded);
        Assert.True(actions.Execute(actions.CreateRequest(SceneActionIDs.RENAME, "Last", [last])).succeeded);
        Assert.True(actions.Execute(save).succeeded);
        string assets = Path.Combine(m_project, "Assets");
        string firstPath = Path.Combine(assets, "First.iscene");
        byte[] prior = File.ReadAllBytes(firstPath);
        Assert.True(actions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [first])).succeeded);
        Assert.True(actions.Execute(actions.CreateRequest(SceneActionIDs.RENAME, "First", [blocked])).succeeded);
        Assert.True(actions.Execute(actions.CreateRequest(SceneActionIDs.RENAME, "Not Saved", [last])).succeeded);
        IEditorDocumentService documents = host.interactions.documents;
        using IDisposable provider = documents.RegisterProvider(new GlobalSaveDocumentProvider(_ => false));
        EditorDocumentContext document = documents.Open("failed.fixture");
        documents.SetDirty(document.documentID);
        int undoCount = host.interactions.GetHistory().undoCount;

        EditorActionResult result = actions.Execute(save);

        Assert.Equal(EditorActionStatus.Failed, result.status);
        Assert.Contains("0 document(s), 1 scene(s)", result.message, StringComparison.Ordinal);
        Assert.Contains(document.assetPath, result.message, StringComparison.Ordinal);
        Assert.Contains("already exists", result.message, StringComparison.Ordinal);
        Assert.True(document.isDirty);
        Assert.False(prior.SequenceEqual(File.ReadAllBytes(firstPath)));
        Assert.True(File.Exists(Path.Combine(assets, "Blocked.iscene")));
        Assert.True(File.Exists(Path.Combine(assets, "Last.iscene")));
        Assert.False(File.Exists(Path.Combine(assets, "Not Saved.iscene")));
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void GlobalSaveCancellationStopsBeforeTheNextDocumentOrScene()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        IEditorActions actions = host.interactions;
        Assert.True(actions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE)).succeeded);
        using var cancellation = new CancellationTokenSource();
        List<string> attempts = [];
        IEditorDocumentService documents = host.interactions.documents;
        using IDisposable provider = documents.RegisterProvider(
            new GlobalSaveDocumentProvider(document =>
            {
                attempts.Add(document.assetPath);
                cancellation.Cancel();
                return true;
            })
        );
        EditorDocumentContext first = documents.Open("first.fixture");
        EditorDocumentContext next = documents.Open("next.fixture");
        documents.SetDirty(first.documentID);
        documents.SetDirty(next.documentID);
        int undoCount = host.interactions.GetHistory().undoCount;

        EditorActionResult result = actions.Execute(new EditorActionRequest(SceneActionIDs.SAVE), cancellation.Token);

        Assert.Equal(EditorActionStatus.Canceled, result.status);
        Assert.Contains("1 document(s), 0 scene(s)", result.message, StringComparison.Ordinal);
        Assert.Equal(first.assetPath, Assert.Single(attempts));
        Assert.False(first.isDirty);
        Assert.True(next.isDirty);
        Assert.Empty(Directory.GetFiles(Path.Combine(m_project, "Assets"), "*.iscene"));
        Assert.Equal(undoCount, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void DeferredSelectionRejectsTheWholeRequestWhenOneTargetDisappears()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject first = host.CreateObject(scene);
        GameObject second = host.CreateObject(scene);
        host.interactions.SetSelection([first, second], first);
        host.interactions.ForSelection("tests/scene", first).Enqueue(SceneActionIDs.DELETE_GAME_OBJECT);
        var request = new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, [EditorObjectReference.Capture(second)]);
        EditorActionResult removed = host.interactions.Execute(request);
        Assert.True(removed.succeeded, removed.message);
        host.Update(0);
        Assert.False(first.isDestroyed);
        Assert.True(second.isDestroyed);
    }

    [Fact]
    public void SceneActionsCreateComponentsAndPropertiesInOneReversibleTransaction()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        IEditorActions actions = host.interactions;
        EditorActionResult sceneResult = actions.Execute( new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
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
                new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [scene])
            );
            Assert.True(objectResult.succeeded, objectResult.message);
            created = Assert.Single(objectResult.objects);
            var type = new TypeRef(new Guid("c6b77335-ec60-4317-9a6a-d6556746a7a3"));
            EditorActionResult componentResult = client.Update(
                operation,
                actions.CreateRequest(SceneActionIDs.ADD_COMPONENT, type, [created])
            );
            Assert.True(componentResult.succeeded, componentResult.message);
            component = Assert.Single(componentResult.objects);
            ScenePropertyAssignment amount = PropertyAssignment(queries!, component, nameof(ActionWorkflowComponent.amount), "42");
            Assert.True(client.Update(operation, actions.CreateRequest(SceneActionIDs.SET_PROPERTY, amount, [component])).succeeded);
            ScenePropertyAssignment link = PropertyAssignment(
                queries!,
                component,
                nameof(ActionWorkflowComponent.linked),
                ReferenceJson(created)
            );
            Assert.True(client.Update(operation, actions.CreateRequest(SceneActionIDs.SET_PROPERTY, link, [component])).succeeded);
            Assert.True(client.Commit(operation).succeeded);
        }
        Assert.Equal(historyCount + 1, host.interactions.GetHistory().undoCount);
        Assert.True(actions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Null(host.identities.Get<GameObject>(created.persistentID));
        Assert.Null(host.identities.Get<ActionWorkflowComponent>(component.persistentID));
        Assert.True(actions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        GameObject restored = host.identities.Get<GameObject>(created.persistentID)!;
        ActionWorkflowComponent restoredComponent = host.identities.Get<ActionWorkflowComponent>(component.persistentID)!;
        Assert.NotNull(restored);
        Assert.Equal(42, restoredComponent.amount);
        Assert.Same(restored, restoredComponent.linked);
        Assert.Same(restored, restoredComponent.gameObject);
        Assert.Equal(historyCount + 1, host.interactions.GetHistory().undoCount);
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), assembly => (
            assembly.GetName().Name!.Contains("Avalonia", StringComparison.Ordinal)
            || assembly.GetName().Name!.StartsWith("Inno.Editor.Panel.", StringComparison.Ordinal)
        ));
    }

    [Fact]
    public void InvalidPropertyAssignmentCannotCommitAPartialCreationBatch()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        int historyCount = host.interactions.GetHistory().undoCount;
        Guid createdID;
        using (EditorHistoryTransaction transaction = host.interactions.history.BeginTransaction("Rejected creation"))
        {
            var creation = new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [EditorObjectReference.Capture(scene)]);
            EditorActionResult result = host.interactions.Execute(creation);
            Assert.True(result.succeeded, result.message);
            EditorObjectReference created = Assert.Single(result.objects);
            createdID = created.persistentID;
            EditorActionRequest addition = host.interactions.CreateRequest(
                SceneActionIDs.ADD_COMPONENT,
                new TypeRef(new Guid("c6b77335-ec60-4317-9a6a-d6556746a7a3")),
                [created]
            );
            EditorActionResult componentResult = host.interactions.Execute(addition);
            Assert.True(componentResult.succeeded, componentResult.message);
            EditorObjectReference component = Assert.Single(componentResult.objects);
            ActionWorkflowComponent live = host.identities.Get<ActionWorkflowComponent>(component.persistentID)!;
            ScenePropertyAssignment locked = PropertyAssignment(queries!, component, nameof(live.locked), "3");
            Assert.False(
                host.interactions.Execute(host.interactions.CreateRequest(SceneActionIDs.SET_PROPERTY, locked, [component])).succeeded
            );
            ScenePropertyAssignment outOfRange = PropertyAssignment(queries!, component, nameof(live.amount), "101");
            Assert.False(
                host.interactions.Execute(host.interactions.CreateRequest(SceneActionIDs.SET_PROPERTY, outOfRange, [component])).succeeded
            );
            ScenePropertyAssignment invalid = PropertyAssignment(queries!, component, nameof(live.amount), "[");
            EditorActionRequest assignment = host.interactions.CreateRequest(SceneActionIDs.SET_PROPERTY, invalid, [component]);
            EditorActionResult rejected = host.interactions.Execute(assignment);
            Assert.False(rejected.succeeded);
            Assert.Equal(0, live.amount);
            Assert.True(transaction.Rollback().succeeded);
        }
        Assert.Null(host.identities.Get<GameObject>(createdID));
        Assert.Equal(historyCount, host.interactions.GetHistory().undoCount);
    }

    private sealed class GlobalSaveDocumentProvider(Func<EditorDocumentContext, bool> save) : EditorDocumentProvider
    {
        public override string id => "tests.global-save";

        public override bool supportsRevert => false;

        public override bool CanOpen(string assetPath) => assetPath.EndsWith(".fixture", StringComparison.Ordinal);

        public override bool Save(EditorDocumentContext context) => save(context);

        public override bool Revert(EditorDocumentContext context) => false;
    }
}
