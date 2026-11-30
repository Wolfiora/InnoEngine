using System;
using System.IO;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void HierarchyMovesUseDecodedPlacementsAndUndoAsOneEdit()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        GameScene other = host.session.scenes.LoadNewSceneAdditive();
        GameObject parent = edits!.CreateGameObject(scene);
        GameObject first = edits.CreateGameObject(scene);
        GameObject second = edits.CreateGameObject(scene);
        EditorActionDescriptor descriptor = Assert.Single(host.interactions.Describe(SceneActionIDs.C_MOVE_GAME_OBJECTS));
        Assert.True(descriptor.transactional);

        var move = new EditorActionRequest(
            descriptor.action,
            descriptor.argumentContract,
            $$"""{"scene":"{{scene.identity.persistentID:D}}","parent":"{{parent.identity.persistentID:D}}","index":null}""",
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)]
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
            SceneActionIDs.C_MOVE_GAME_OBJECTS,
            new SceneObjectMove { scene = scene.identity.persistentID, parent = first.identity.persistentID },
            [EditorObjectReference.Capture(parent)]
        );
        EditorActionAvailability refused = host.interactions.Query(cycle);
        Assert.Equal("A selection cannot be moved beneath itself.", refused.reason);
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(cycle).status);

        EditorActionRequest stale = host.interactions.CreateRequest(
            SceneActionIDs.C_MOVE_GAME_OBJECTS,
            new SceneObjectMove { scene = Guid.NewGuid() },
            [EditorObjectReference.Capture(parent)]
        );
        Assert.False(host.interactions.Query(stale).canExecute);

        EditorActionRequest transfer = host.interactions.CreateRequest(
            SceneActionIDs.C_MOVE_GAME_OBJECTS,
            new SceneObjectMove { scene = other.identity.persistentID },
            [EditorObjectReference.Capture(parent)]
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
    public void SceneOrderingAndHierarchySavesRunWithoutPresentationDropTargets()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene first = host.session.scenes.LoadNewSceneAdditive();
        GameScene second = host.session.scenes.LoadNewSceneAdditive();
        int before = host.session.scenes.GetSceneIndex(second);
        Assert.True(before > 0);

        EditorActionRequest reorder = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_SCENE_INDEX,
            0,
            [EditorObjectReference.Capture(second)]
        );
        EditorActionResult reordered = host.interactions.Execute(reorder);
        Assert.True(reordered.succeeded, reordered.message);
        Assert.Equal(0, host.session.scenes.GetSceneIndex(second));
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(before, host.session.scenes.GetSceneIndex(second));
        EditorActionRequest outside = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_SCENE_INDEX,
            host.session.scenes.loadedScenes.Count,
            [EditorObjectReference.Capture(second)]
        );
        Assert.False(host.interactions.Query(outside).canExecute);

        GameObject root = edits!.CreateGameObject(first);
        EditorActionResult prefab = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SAVE_PREFAB_ASSET, string.Empty, [EditorObjectReference.Capture(root)])
        );
        Assert.True(prefab.succeeded, prefab.message);
        string prefabPath = prefab.values[SceneActionIDs.C_PATH_VALUE];
        string prefabFile = Path.Combine(m_project, "Assets", prefabPath);
        Assert.True(File.Exists(prefabFile));
        byte[] original = File.ReadAllBytes(prefabFile);
        edits.RenameGameObject(root, "OverwrittenRoot");
        EditorActionRequest overwrite = host.interactions.CreateRequest(
            SceneActionIDs.C_OVERWRITE_PREFAB_ASSET,
            prefabPath,
            [EditorObjectReference.Capture(root)]
        );
        EditorActionResult overwritten = host.interactions.Execute(overwrite);
        Assert.True(overwritten.succeeded, overwritten.message);
        Assert.Equal(prefabPath, overwritten.values[SceneActionIDs.C_PATH_VALUE]);
        Assert.NotEqual(original, File.ReadAllBytes(prefabFile));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(prefabFile)!, "*.iprefab"));
        Assert.False(
            host.interactions.Query(
                host.interactions.CreateRequest(
                    SceneActionIDs.C_OVERWRITE_PREFAB_ASSET,
                    "Missing.iprefab",
                    [EditorObjectReference.Capture(root)]
                )
            ).canExecute
        );

        EditorActionResult saved = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SAVE_SCENE_TO_DIRECTORY, string.Empty, [EditorObjectReference.Capture(first)])
        );
        Assert.True(saved.succeeded, saved.message);
        Assert.True(File.Exists(Path.Combine(m_project, "Assets", saved.values[SceneActionIDs.C_PATH_VALUE])));
    }
}
