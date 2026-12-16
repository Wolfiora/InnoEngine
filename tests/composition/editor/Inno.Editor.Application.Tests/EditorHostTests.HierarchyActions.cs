using System;
using System.IO;
using System.Threading.Tasks;
using Xunit;
using Inno.Core.Identity;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void HierarchyMoveUsesTheCapturedSelectionAndSharedUndo()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject parent = host.CreateObject(scene);
        GameObject first = host.CreateObject(scene);
        GameObject second = host.CreateObject(scene);
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.MOVE_GAME_OBJECTS,
            new SceneObjectMove(),
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second), EditorObjectReference.Capture(parent)]
        );
        Assert.True(host.interactions.Query(request).canExecute);
        Assert.True(host.interactions.Execute(request).succeeded);
        Assert.Same(parent.transform, first.transform.parent);
        Assert.Same(parent.transform, second.transform.parent);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Null(first.transform.parent);
        Assert.Null(second.transform.parent);
    }

    [Fact]
    public void HierarchyMovesUseDecodedPlacementsAndUndoAsOneEdit()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameScene other = host.scenes.LoadNewSceneAdditive();
        GameObject parent = host.CreateObject(scene);
        GameObject first = host.CreateObject(scene);
        GameObject second = host.CreateObject(scene);
        GameObject untouched = host.CreateObject(scene);
        EditorActionDescriptor descriptor = Assert.Single(host.interactions.Describe(SceneActionIDs.MOVE_GAME_OBJECTS));
        Assert.True(descriptor.transactional);

        EditorActionRequest reorder = host.interactions.CreateRequest(
            descriptor.action,
            new SceneObjectMove { index = 0 },
            [EditorObjectReference.Capture(second), EditorObjectReference.Capture(first), EditorObjectReference.Capture(scene)]
        );
        Assert.True(host.interactions.Execute(reorder).succeeded);
        Assert.Equal(0, second.transform.siblingIndex);
        Assert.Equal(1, first.transform.siblingIndex);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(0, parent.transform.siblingIndex);
        Assert.Equal(1, first.transform.siblingIndex);
        Assert.Equal(2, second.transform.siblingIndex);
        Assert.Equal(3, untouched.transform.siblingIndex);

        var move = new EditorActionRequest(
            descriptor.action,
            descriptor.argumentContract,
            """{"index":null}""",
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second), EditorObjectReference.Capture(parent)]
        );
        EditorActionResult moved = host.interactions.Execute(move);
        Assert.True(moved.succeeded, moved.message);
        Assert.Same(parent.transform, first.transform.parent);
        Assert.Same(parent.transform, second.transform.parent);
        Assert.Equal(1, second.transform.siblingIndex);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Null(first.transform.parent);
        Assert.Null(second.transform.parent);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.Same(parent.transform, second.transform.parent);

        EditorActionRequest cycle = host.interactions.CreateRequest(
            SceneActionIDs.MOVE_GAME_OBJECTS,
            new SceneObjectMove(),
            [EditorObjectReference.Capture(parent), EditorObjectReference.Capture(first)]
        );
        EditorActionAvailability refused = host.interactions.Query(cycle);
        Assert.Equal("A selection cannot be moved beneath itself.", refused.reason);
        Assert.Equal(EditorActionStatus.Rejected, host.interactions.Execute(cycle).status);

        var staleScene = new EditorObjectReference(EditorObjectReference.Capture(scene).runtimeIdentity, Guid.NewGuid());
        var stale = new EditorActionRequest(
            move.action,
            move.argumentContract,
            move.argumentJson!,
            [EditorObjectReference.Capture(parent), staleScene]
        );
        Assert.False(host.interactions.Query(stale).canExecute);

        EditorActionRequest transfer = host.interactions.CreateRequest(
            SceneActionIDs.MOVE_GAME_OBJECTS,
            new SceneObjectMove(),
            [EditorObjectReference.Capture(parent), EditorObjectReference.Capture(other)]
        );
        EditorActionResult transferred = host.interactions.Execute(transfer);
        Assert.True(transferred.succeeded, transferred.message);
        Assert.Same(other, parent.scene);
        Assert.Same(other, first.scene);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Same(scene, parent.scene);
        Assert.Same(parent.transform, first.transform.parent);
    }

    [Fact]
    public void StaleHierarchyPlacementAndUnavailableSelectionLeaveHistoryUntouched()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject parent = host.CreateObject(scene);
        GameObject first = host.CreateObject(scene);
        GameObject second = host.CreateObject(scene);
        EditorObjectReference sceneReference = EditorObjectReference.Capture(scene);
        SceneObjectSnapshot view = queries!.GetObjects(sceneReference)[0];
        Assert.True(queries.IsHierarchyCurrent(view));
        EditorObjectReference[] captured =
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second), EditorObjectReference.Capture(parent)];
        var placement = new SceneObjectMove
        {
            expectedHierarchyRevision = view.hierarchyRevision
        };
        EditorActionRequest guarded = host.interactions.CreateRequest(SceneActionIDs.MOVE_GAME_OBJECTS, placement, captured);
        Assert.True(host.interactions.Query(guarded).canExecute);

        second.transform.SetSiblingIndex(0);
        Assert.False(queries.IsHierarchyCurrent(view));
        Assert.False(host.interactions.Query(guarded).canExecute);
        Assert.False(host.interactions.Execute(guarded).succeeded);
        Assert.Null(first.transform.parent);
        Assert.Null(second.transform.parent);

        placement.expectedHierarchyRevision = null;
        EditorActionRequest staleSelection = host.interactions.CreateRequest(SceneActionIDs.MOVE_GAME_OBJECTS, placement, captured);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.True(second.isDestroyed);
        Assert.False(host.interactions.Execute(staleSelection).succeeded);
        Assert.Null(first.transform.parent);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
    }

    [Fact]
    public async Task SceneOrderingAndHierarchySavesRunWithoutPresentationDropTargets()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene first = host.scenes.LoadNewSceneAdditive();
        GameScene second = host.scenes.LoadNewSceneAdditive();
        int before = host.scenes.GetSceneIndex(second);
        Assert.True(before > 0);
        GameScene? active = host.scenes.activeScene;
        EditorObjectReference secondReference = EditorObjectReference.Capture(second);
        SceneObjectSnapshot secondSnapshot = Assert.IsType<SceneObjectSnapshot>(queries!.FindHierarchyTarget(secondReference));
        Assert.Equal(before, secondSnapshot.collectionIndex);
        Assert.Null(secondSnapshot.siblingIndex);
        Assert.Equal(SceneEditStatus.NoChange, (await edits!.SetSceneIndexAsync(secondSnapshot, before)).status);

        EditorActionRequest reorder = host.interactions.CreateRequest(
            SceneActionIDs.SET_SCENE_INDEX,
            0,
            [secondReference]
        );
        EditorActionResult reordered = host.interactions.Execute(reorder);
        Assert.True(reordered.succeeded, reordered.message);
        Assert.Equal(0, host.scenes.GetSceneIndex(second));
        Assert.Same(active, host.scenes.activeScene);
        Assert.Equal(SceneEditStatus.Conflict, (await edits.SetSceneIndexAsync(secondSnapshot, before)).status);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(before, host.scenes.GetSceneIndex(second));
        EditorActionRequest outside = host.interactions.CreateRequest(
            SceneActionIDs.SET_SCENE_INDEX,
            host.scenes.loadedScenes.Count,
            [EditorObjectReference.Capture(second)]
        );
        Assert.False(host.interactions.Query(outside).canExecute);

        GameObject root = host.CreateObject(first);
        EditorActionResult prefab = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.SAVE_PREFAB_ASSET, string.Empty, [EditorObjectReference.Capture(root)])
        );
        Assert.True(prefab.succeeded, prefab.message);
        string prefabPath = prefab.values[SceneActionIDs.PATH_VALUE];
        string prefabFile = Path.Combine(m_project, "Assets", prefabPath);
        Assert.True(File.Exists(prefabFile));
        byte[] original = File.ReadAllBytes(prefabFile);
        Assert.True(
            (await edits!.RenameGameObjectAsync(
                queries!.FindHierarchyTarget(EditorObjectReference.Capture(root))!,
                "OverwrittenRoot"
            )).succeeded
        );
        EditorActionRequest overwrite = host.interactions.CreateRequest(
            SceneActionIDs.OVERWRITE_PREFAB_ASSET,
            prefabPath,
            [EditorObjectReference.Capture(root)]
        );
        EditorActionResult overwritten = host.interactions.Execute(overwrite);
        Assert.True(overwritten.succeeded, overwritten.message);
        Assert.Equal(prefabPath, overwritten.values[SceneActionIDs.PATH_VALUE]);
        Assert.NotEqual(original, File.ReadAllBytes(prefabFile));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(prefabFile)!, "*.iprefab"));
        Assert.False(
            host.interactions.Query(
                host.interactions.CreateRequest(
                    SceneActionIDs.OVERWRITE_PREFAB_ASSET,
                    "Missing.iprefab",
                    [EditorObjectReference.Capture(root)]
                )
            ).canExecute
        );

        EditorActionResult saved = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.SAVE_SCENE_TO_DIRECTORY, string.Empty, [EditorObjectReference.Capture(first)])
        );
        Assert.True(saved.succeeded, saved.message);
        Assert.True(File.Exists(Path.Combine(m_project, "Assets", saved.values[SceneActionIDs.PATH_VALUE])));
    }
}
