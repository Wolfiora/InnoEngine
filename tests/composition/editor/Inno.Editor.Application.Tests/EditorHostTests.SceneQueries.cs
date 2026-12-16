using System;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ModuleInspectionExposesSceneFeaturesAndOmitsDocumentStorage()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorModuleInfo[] rows = [..host.interactions.DescribeModules()];
        Assert.Contains(rows, row => row.isModule && row.name == nameof(SceneQueries) && row.source == "Built-in");
        Assert.Contains(rows, row => row.isModule && row.name == nameof(SceneEdits) && row.source == "Built-in");
        Assert.DoesNotContain(rows, row => row.name is nameof(SceneDocumentStore) or nameof(Graph.GraphDocumentStore));
    }

    [Fact]
    public void NeutralSceneQueriesDiscoverTargetsAndTypesForTheSharedActionPath()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        EditorActionResult createdScene = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.CREATE_SCENE));
        Assert.True(createdScene.succeeded, createdScene.message);
        SceneObjectSnapshot scene = Assert.Single(queries!.GetScenes());
        Assert.Equal(Assert.Single(createdScene.objects), scene.reference);
        Assert.Equal(scene.reference, scene.scene);
        Assert.Null(scene.parent);
        Assert.Equal(SceneObjectKind.Scene, scene.kind);
        EditorActionResult createdObject = host.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.CREATE_GAME_OBJECT, [scene.reference])
        );
        Assert.True(createdObject.succeeded, createdObject.message);
        SceneObjectSnapshot owner = Assert.Single(queries.GetObjects(scene.reference));
        Assert.Equal(scene.reference, owner.parent);
        SceneTypeSnapshot type = Assert.Single(
            queries.GetTypes(SceneObjectKind.Component).Where(value => value.name == typeof(ActionWorkflowComponent).FullName)
        );
        EditorActionDescriptor add = Assert.Single(host.interactions.Describe(SceneActionIDs.ADD_COMPONENT));
        var request = new EditorActionRequest(add.action, add.argumentContract, "\"" + type.typeID + "\"", [owner.reference]);
        EditorActionResult added = host.interactions.Execute(request);
        Assert.True(added.succeeded, added.message);
        SceneObjectSnapshot component = Assert.Single(queries.GetComponents(owner.reference).Where(value => value.typeID == type.typeID));
        Assert.Equal(Assert.Single(added.objects), component.reference);
        Assert.Equal(owner.reference, component.parent);
        Assert.Equal(scene.reference, component.scene);
        Assert.False(component.isMissing);
        Assert.True(component.isEditable);
        int history = host.interactions.GetHistory().undoCount;
        EditorSelectionSnapshot selection = host.interactions.GetSelection();
        Assert.Single(queries.GetObjects(scene.reference, count: 1));
        Assert.Empty(queries.GetObjects(scene.reference, offset: 1));
        Assert.Empty(queries.GetSystems(scene.reference));
        Assert.NotEmpty(queries.GetTypes(SceneObjectKind.System));
        Assert.Equal(history, host.interactions.GetHistory().undoCount);
        Assert.Equal(selection.version, host.interactions.GetSelection().version);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.DoesNotContain(queries.GetComponents(owner.reference), value => value.reference == component.reference);
        Assert.Equal(type.typeID, component.typeID);
        Assert.Equal(owner.reference, component.parent);
        Assert.Throws<ArgumentOutOfRangeException>(() => queries.GetScenes(offset: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => queries.GetScenes(count: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => queries.GetScenes(count: 1001));
        Assert.Throws<ArgumentOutOfRangeException>(() => queries.GetTypes(SceneObjectKind.Object));
    }

    [Fact]
    public void SceneQueriesRejectForeignRetiredWrongKindAndWrongThreadTargets()
    {
        using var otherFixture = new EditorHostTests();
        using InteractionFixture first = OpenInteractions(CreateOptions());
        Assert.True(first.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = first.scenes.LoadNewSceneAdditive();
        GameObject owner = scene.CreateObject("Captured");
        EditorObjectReference sceneReference = EditorObjectReference.Capture(scene);
        EditorObjectReference ownerReference = EditorObjectReference.Capture(owner);
        using InteractionFixture other = OpenInteractions(otherFixture.CreateOptions());
        SceneObjectSnapshot captured = Assert.Single(queries!.GetObjects(sceneReference));
        EditorObjectReference foreign = EditorObjectReference.Capture(other.scenes.LoadNewSceneAdditive());
        Assert.Throws<ArgumentException>(() => queries.GetObjects(foreign));
        Assert.Throws<ArgumentException>(() => queries.GetObjects(ownerReference));
        Assert.Throws<ArgumentException>(() => queries.GetComponents(sceneReference));
        var mismatched = new EditorObjectReference(ownerReference.runtimeIdentity, Guid.NewGuid());
        Assert.Throws<ArgumentException>(() => queries.GetComponents(mismatched));
        Exception? wrongThread = null;
        var worker = new Thread(() => wrongThread = Record.Exception(() => queries.GetScenes()));
        worker.Start();
        worker.Join();
        Assert.IsType<InvalidOperationException>(wrongThread);
        Assert.Throws<InvalidOperationException>(() => scene.DestroyObject(owner));
        Assert.True(first.interactions.Execute(new EditorActionRequest(SceneActionIDs.DELETE_GAME_OBJECT, [ownerReference])).succeeded);
        Assert.Throws<ArgumentException>(() => queries.GetComponents(ownerReference));
        Assert.Equal("Captured", captured.name);
        other.Dispose();
        first.Dispose();
        Assert.Throws<InvalidOperationException>(() => queries.GetScenes());
        Assert.Equal(ownerReference, captured.reference);
    }
}
