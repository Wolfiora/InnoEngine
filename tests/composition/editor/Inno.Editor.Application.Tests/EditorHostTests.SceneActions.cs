using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public void SceneAssetDiscoverySuppliesAFreshOpenTargetAfterProjectRestart()
    {
        ProjectID projectID;
        Guid assetID;
        Guid typeID;
        EditorObjectReference retiredTarget;
        using (InteractionFixture first = OpenInteractions(CreateOptions()))
        {
            projectID = first.project.settings.projectID;
            Assert.True(first.interactions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE)).succeeded);
            Assert.True(first.interactions.Execute(new EditorActionRequest(SceneActionIDs.SAVE)).succeeded);
            Assert.True(first.interactions.TryGetModule(out SceneQueries? queries));
            SceneAssetSnapshot asset = Assert.Single(queries!.GetAssets().Where(value => value.openTarget.HasValue));
            Assert.Equal(projectID, asset.projectID);
            assetID = asset.persistentID;
            typeID = asset.typeID;
            retiredTarget = asset.openTarget!.Value;
        }

        using InteractionFixture reopened = OpenInteractions(CreateOptions());
        Assert.True(reopened.interactions.TryGetModule(out SceneQueries? discovered));
        Assert.Empty(discovered!.GetScenes());
        SceneAssetSnapshot sameAsset = Assert.Single(
            discovered.GetAssets().Where(value => value.persistentID == assetID && value.typeID == typeID)
        );
        Assert.Equal(projectID, sameAsset.projectID);
        EditorObjectReference target = sameAsset.openTarget!.Value;
        Assert.NotEqual(retiredTarget.runtimeIdentity, target.runtimeIdentity);
        Assert.False(
            reopened.interactions.Execute(
                new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [retiredTarget])
            ).succeeded
        );
        EditorActionResult opened = reopened.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [target])
        );
        Assert.True(opened.succeeded, opened.message);
        Assert.Single(discovered.GetScenes());
    }

    [Fact]
    public void SceneAssetDiscoveryUsesTheAppliedProjectIdentityWithoutReopening()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE)).succeeded);
        Assert.True(host.interactions.Execute(new EditorActionRequest(SceneActionIDs.SAVE)).succeeded);
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        Assert.True(host.interactions.TryGetModule(out ProjectSettingsEditor? settings));
        ProjectID original = host.project.settings.projectID;
        SceneAssetSnapshot before = Assert.Single(queries!.GetAssets().Where(value => value.openTarget.HasValue));
        Assert.Equal(original, before.projectID);
        var renamed = new ProjectID("tests.renamed-identity");
        Assert.NotEqual(original, renamed);
        ProjectSettingsEdit edit = settings!.CaptureEdit(
            new Dictionary<ProjectSettingID, ISerializable>
            {
                [new ProjectSettingID(
                    ProjectIdentitySettings.SETTING_PROTOCOL_ID
                )] = new ProjectIdentitySettings { projectId = renamed.value }
            },
            null,
            settings.ownerID,
            settings.revision
        );
        EditorActionResult applied = host.interactions.Execute(
            host.interactions.CreateRequest(SettingsActionIDs.APPLY_PROJECT, edit)
        );
        Assert.True(applied.succeeded, applied.message);
        Assert.Equal(renamed, host.project.settings.projectID);
        SceneAssetSnapshot after = Assert.Single(
            queries.GetAssets().Where(value => value.persistentID == before.persistentID && value.typeID == before.typeID)
        );
        Assert.Equal(renamed, after.projectID);
        Assert.Equal(before.openTarget, after.openTarget);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(
            original,
            Assert.Single(queries.GetAssets().Where(value => value.persistentID == before.persistentID)).projectID
        );
    }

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
    public void SceneOpenTargetRejectsSamePathMetadataReplacementAndAnotherProject()
    {
        string replacementProject = m_project + "-replacement";
        string mountSourceProject = m_project + "-mount-source";
        string replacementMountRoot = m_project + "-replacement-mount";
        try
        {
            using InteractionFixture host = OpenInteractions(CreateOptions());
            using InteractionFixture replacement = OpenInteractions(CreateOptions(projectDirectory: replacementProject));
            using InteractionFixture mountSource = OpenInteractions(CreateOptions(projectDirectory: mountSourceProject));
            Assert.NotEqual(host.project.settings.projectID, replacement.project.settings.projectID);

            EditorActionResult created = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
            Assert.True(created.succeeded, created.message);
            EditorObjectReference scene = Assert.Single(created.objects);
            Assert.True(host.interactions.Execute(new EditorActionRequest(SceneActionIDs.SAVE)).succeeded);
            Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
            SceneAssetSnapshot originalAsset = Assert.Single(queries!.GetAssets().Where(value => value.openTarget.HasValue));
            EditorObjectReference oldTarget = originalAsset.openTarget!.Value;
            Assert.True(host.interactions.Execute(new EditorActionRequest(SceneActionIDs.UNLOAD_SCENE, [scene])).succeeded);

            EditorActionResult replacementCreated = replacement.interactions.Execute(
                new EditorActionRequest(SceneActionIDs.CREATE_SCENE)
            );
            Assert.True(replacementCreated.succeeded, replacementCreated.message);
            Assert.True(replacement.interactions.Execute(new EditorActionRequest(SceneActionIDs.SAVE)).succeeded);
            Assert.True(replacement.interactions.TryGetModule(out SceneQueries? replacementQueries));
            SceneAssetSnapshot replacementAsset = Assert.Single(
                replacementQueries!.GetAssets().Where(value => value.openTarget.HasValue)
            );
            Assert.NotEqual(originalAsset.persistentID, replacementAsset.persistentID);
            Assert.False(
                host.interactions.Execute(
                    new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [replacementAsset.openTarget!.Value])
                ).succeeded
            );

            File.Copy(
                Path.Combine(replacementProject, "Assets", replacementAsset.path + ".imeta"),
                Path.Combine(m_project, "Assets", originalAsset.path + ".imeta"),
                overwrite: true
            );
            host.project.assets.Rescan();
            SceneAssetSnapshot currentAsset = Assert.Single(
                queries.GetAssets().Where(value => value.path == originalAsset.path && value.openTarget.HasValue)
            );
            Assert.Equal(replacementAsset.persistentID, currentAsset.persistentID);
            Assert.True(
                host.project.assets.TryGetFileSystemEntry(
                    new AssetPath(new AssetSourceID(), currentAsset.path),
                    out AssetFileEntry currentEntry
                )
            );
            Assert.NotEqual(currentAsset.persistentID, currentEntry.identity.persistentID);
            Assert.NotEqual(oldTarget.runtimeIdentity, currentAsset.openTarget!.Value.runtimeIdentity);
            Assert.False(
                host.interactions.Execute(
                    new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [oldTarget])
                ).succeeded
            );
            Assert.Empty(queries.GetScenes());

            EditorActionResult mountSourceCreated = mountSource.interactions.Execute(
                new EditorActionRequest(SceneActionIDs.CREATE_SCENE)
            );
            Assert.True(mountSourceCreated.succeeded, mountSourceCreated.message);
            Assert.True(mountSource.interactions.Execute(new EditorActionRequest(SceneActionIDs.SAVE)).succeeded);
            Assert.True(mountSource.interactions.TryGetModule(out SceneQueries? mountSourceQueries));
            SceneAssetSnapshot mountSourceAsset = Assert.Single(
                mountSourceQueries!.GetAssets().Where(value => value.openTarget.HasValue)
            );
            Assert.NotEqual(currentAsset.persistentID, mountSourceAsset.persistentID);

            string mountedAssetPath = Path.Combine(replacementMountRoot, originalAsset.path);
            Directory.CreateDirectory(Path.GetDirectoryName(mountedAssetPath)!);
            File.Copy(Path.Combine(mountSourceProject, "Assets", mountSourceAsset.path), mountedAssetPath);
            File.Copy(
                Path.Combine(mountSourceProject, "Assets", mountSourceAsset.path + ".imeta"),
                mountedAssetPath + ".imeta"
            );
            AssetSourceMount[] sourceMounts = host.project.assets.sourceMounts
                .Select(
                    mount => (
                        mount.id == new AssetSourceID()
                        ? new AssetSourceMount(
                            mount.id,
                            replacementMountRoot,
                            isReadOnly: false,
                            dependencies: mount.dependencySourceIDs
                        )
                        : mount
                    )
                )
                .ToArray();
            host.project.assets.ReplaceSourceMounts(sourceMounts);
            Assert.Equal(
                replacementMountRoot,
                host.project.assets.sourceMounts.Single(mount => mount.id == new AssetSourceID()).rootPath
            );
            SceneAssetSnapshot mountedAsset = Assert.Single(
                queries.GetAssets().Where(value => value.path == originalAsset.path && value.openTarget.HasValue)
            );
            Assert.Equal(mountSourceAsset.persistentID, mountedAsset.persistentID);
            Assert.True(
                host.project.assets.TryGetFileSystemEntry(
                    new AssetPath(new AssetSourceID(), mountedAsset.path),
                    out AssetFileEntry mountedEntry
                )
            );
            Assert.NotEqual(mountedAsset.persistentID, mountedEntry.identity.persistentID);
            Assert.NotEqual(currentAsset.openTarget!.Value.runtimeIdentity, mountedEntry.identity.runtimeIdentity);
            Assert.False(
                host.interactions.Execute(
                    new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [currentAsset.openTarget!.Value])
                ).succeeded
            );
            Assert.Empty(queries.GetScenes());
        }
        finally
        {
            foreach (string directory in new[] { replacementProject, mountSourceProject, replacementMountRoot })
            {
                if (Directory.Exists(directory))
                {
                    Directory.Delete(directory, recursive: true);
                }
            }
        }
    }

    [Fact]
    public void SceneAssetOpenDistinguishesUnindexedFilesFromDeletedTargetsAndOtherTypes()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        string assetRoot = Path.Combine(m_project, "Assets");
        Directory.CreateDirectory(assetRoot);
        string pendingPath = Path.Combine(assetRoot, "pending");
        Directory.CreateDirectory(pendingPath);
        host.project.assets.Rescan();
        Assert.True(host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "pending"), out AssetFileEntry pending));
        var pendingTarget = new EditorObjectReference(pending);
        EditorActionResult notIndexed = host.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [pendingTarget])
        );
        Assert.False(notIndexed.succeeded);
        Assert.Contains("not yet been indexed", notIndexed.message, StringComparison.OrdinalIgnoreCase);
        Directory.Delete(pendingPath);
        host.project.assets.Rescan();
        EditorActionResult deleted = host.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [pendingTarget])
        );
        Assert.False(deleted.succeeded);
        Assert.NotEqual(notIndexed.message, deleted.message);

        string textPath = Path.Combine(assetRoot, "not-a-scene.txt");
        File.WriteAllText(textPath, "text");
        host.project.assets.Rescan();
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "not-a-scene.txt"), out AssetFileEntry otherType)
        );
        EditorActionResult typeMismatch = host.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [new EditorObjectReference(otherType)])
        );
        Assert.False(typeMismatch.succeeded);
        Assert.Contains("Only current scene assets", typeMismatch.message);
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
        EditorActionResult saved = actions.Execute(new EditorActionRequest(SceneActionIDs.SAVE));
        Assert.True(saved.succeeded, saved.message);
        string path = Assert.Single(Directory.GetFiles(Path.Combine(m_project, "Assets"), "*.iscene"));
        Assert.True(
            host.project.assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), Path.GetFileName(path)), out AssetFileEntry entry)
        );
        EditorActionResult closed = actions.Execute(new EditorActionRequest(SceneActionIDs.UNLOAD_SCENE, [scene]));
        Assert.True(closed.succeeded, closed.message);
        Assert.Null(host.identities.Get<GameObject>(objectID));
        var load = new EditorActionRequest(SceneActionIDs.LOAD_SCENE_ASSET, [new EditorObjectReference(entry)]);
        EditorActionResult opened = actions.Execute(load);
        Assert.True(opened.succeeded, opened.message);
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
    public void DeferredArgumentsAreCopiedBeforeTheCallerChangesThem()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject owner = edits!.CreateGameObject(scene);
        ActionWorkflowComponent component = (ActionWorkflowComponent)edits.AddComponent(owner, typeof(ActionWorkflowComponent));
        ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(component, nameof(component.amount), 37);
        host.interactions.For("tests/scene", component).Enqueue(SceneActionIDs.SET_PROPERTY, assignment);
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
        using InteractionFixture host = OpenInteractions(CreateOptions());
        using EventHub events = host.interactions.events.CreateHub();
        EditorActionCompletedEvent? observed = null;
        events.Listen<EditorActionCompletedEvent>(completed =>
        {
            observed = completed;
            throw new InvalidOperationException("Rejected UI observer");
        });
        EditorActionResult result = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        Assert.True(result.succeeded, result.message);
        Assert.NotNull(observed);
        Assert.False(observed.isPresentation);
        Assert.NotNull(host.identities.Get<GameScene>(Assert.Single(result.objects).persistentID));
        EditorActionResult presented = host.interactions.For("tests/presentation", null).Execute(SceneActionIDs.CREATE_SCENE);
        Assert.True(presented.succeeded, presented.message);
        Assert.True(observed.isPresentation);
    }

    [Fact]
    public void DeferredSelectionRejectsTheWholeRequestWhenOneTargetDisappears()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject first = edits!.CreateGameObject(scene);
        GameObject second = edits.CreateGameObject(scene);
        host.interactions.SetSelection([first, second], first);
        host.interactions.ForSelection("tests/scene", first).Enqueue(SceneActionIDs.DELETE_GAME_OBJECT);
        var request = new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, [new EditorObjectReference(second)]);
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
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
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
            ActionWorkflowComponent live = host.identities.Get<ActionWorkflowComponent>(component.persistentID)!;
            ScenePropertyAssignment amount = edits!.CreatePropertyAssignment(live, nameof(live.amount), 42);
            Assert.True(client.Update(operation, actions.CreateRequest(SceneActionIDs.SET_PROPERTY, amount, [component])).succeeded);
            GameObject owner = host.identities.Get<GameObject>(created.persistentID)!;
            ScenePropertyAssignment link = edits.CreatePropertyAssignment(live, nameof(live.linked), owner);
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
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        int historyCount = host.interactions.GetHistory().undoCount;
        Guid createdID;
        using (EditorHistoryTransaction transaction = host.interactions.history.BeginTransaction("Rejected creation"))
        {
            var creation = new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [new EditorObjectReference(scene)]);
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
            Assert.Throws<InvalidOperationException>(() => edits!.CreatePropertyAssignment(live, nameof(live.locked), 3));
            Assert.Throws<ArgumentOutOfRangeException>(() => edits!.CreatePropertyAssignment(live, nameof(live.amount), 101));
            ScenePropertyAssignment invalid = edits!.CreatePropertyAssignment(live, nameof(live.amount), 4);
            invalid.data = invalid.data[..(invalid.data.Length / 2)];
            EditorActionRequest assignment = host.interactions.CreateRequest(SceneActionIDs.SET_PROPERTY, invalid, [component]);
            EditorActionResult rejected = host.interactions.Execute(assignment);
            Assert.False(rejected.succeeded);
            Assert.Equal(0, live.amount);
            Assert.True(transaction.Rollback().succeeded);
        }
        Assert.Null(host.identities.Get<GameObject>(createdID));
        Assert.Equal(historyCount, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void DeferredSelectionRequestsKeepTheirOriginalTargets()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject first = edits!.CreateGameObject(scene);
        GameObject second = edits.CreateGameObject(scene);
        GameObject unrelated = edits.CreateGameObject(scene);
        host.interactions.SetSelection([first, second], first);
        host.interactions.ForSelection("tests/scene", first).Enqueue(SceneActionIDs.DELETE_GAME_OBJECT);
        host.interactions.SetSelection(unrelated);
        host.Update(0);
        Assert.True(first.isDestroyed);
        Assert.True(second.isDestroyed);
        Assert.False(unrelated.isDestroyed);
        Assert.Equal(unrelated.identity.persistentID, Assert.Single(host.interactions.GetSelection().references).persistentID);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.NotNull(host.identities.Get<GameObject>(first.identity.persistentID));
        Assert.NotNull(host.identities.Get<GameObject>(second.identity.persistentID));
    }
}
