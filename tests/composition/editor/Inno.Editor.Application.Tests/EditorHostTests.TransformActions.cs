using System;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Mathematics;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void TransformGestureUsesExplicitWorldValuesAndOneReversibleHistoryEntry()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject parent = edits!.CreateGameObject(scene);
        parent.transform.localPosition = new Vector3(10, 0, 0);
        Transform target = edits.CreateGameObject(scene, parent.transform).transform;
        Vector3 originalPosition = target.localPosition;
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        int before = host.interactions.GetHistory().undoCount;
        using var gesture = new EditorEditGesture(host.interactions, "Move child");
        using EventHub events = host.interactions.events.CreateHub();
        int preparationCount = 0;
        events.Listen<EditorOperationPreparingEvent>(_ => preparationCount++);
        foreach (float x in new[] { 12f, 15f })
        {
            var assignment = new SceneTransformAssignment { worldSpace = true, position = new Vector3(x, 0, 0) };
            EditorActionRequest request = host.interactions.CreateRequest(SceneActionIDs.C_SET_TRANSFORM, assignment, [reference]);
            EditorActionResult result = gesture.Execute(request);
            Assert.True(result.succeeded, result.message);
        }
        Assert.Equal(0, preparationCount);
        Assert.Equal(new Vector3(5, 0, 0), target.localPosition);
        Assert.True(gesture.isActive);
        gesture.Commit();
        Assert.False(gesture.isActive);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(originalPosition, target.localPosition);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.Equal(new Vector3(15, 0, 0), target.worldPosition);
    }

    [Fact]
    public void RejectedTransformChannelCancelsTheEntireGesture()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        Transform target = edits!.CreateGameObject(host.scenes.LoadNewSceneAdditive()).transform;
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        int before = host.interactions.GetHistory().undoCount;
        using var gesture = new EditorEditGesture(host.interactions, "Rejected drag");
        var translation = new SceneTransformAssignment { position = new Vector3(2, 3, 4) };
        Assert.True(gesture.Execute(host.interactions.CreateRequest(SceneActionIDs.C_SET_TRANSFORM, translation, [reference])).succeeded);
        var invalid = new SceneTransformAssignment { rotation = new Quaternion(0, 0, 0, 0) };
        EditorActionResult result = gesture.Execute(host.interactions.CreateRequest(SceneActionIDs.C_SET_TRANSFORM, invalid, [reference]));
        Assert.Equal(EditorActionStatus.Unavailable, result.status);
        Assert.False(gesture.isActive);
        Assert.Equal(Vector3.ZERO, target.localPosition);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void WorldTransformRejectsASingularParentWithoutChangingTheChild()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject parent = edits!.CreateGameObject(scene);
        Transform target = edits.CreateGameObject(scene, parent.transform).transform;
        parent.transform.localScale = Vector3.ZERO;
        int before = host.interactions.GetHistory().undoCount;
        var assignment = new SceneTransformAssignment { worldSpace = true, position = new Vector3(2, 3, 4) };
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_TRANSFORM,
            assignment,
            [EditorObjectReference.Capture(target)]
        );
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(request).status);
        Assert.Equal(Vector3.ZERO, target.localPosition);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void SystemEnabledStateUsesTheDeclaredLifecycleAction()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameSystem system = edits!.AddSystem(host.scenes.LoadNewSceneAdditive(), typeof(ActionWorkflowSystem));
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_ENABLED,
            false,
            [EditorObjectReference.Capture(system)]
        );
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.False(system.enabled);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.True(system.enabled);
    }
}
