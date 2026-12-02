using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void DuplicateRemapsInternalReferencesAndUndoesAsOneEntry()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject parent = edits!.CreateGameObject(scene);
        GameObject child = edits.CreateGameObject(scene, parent.transform);
        GameObject outside = edits.CreateGameObject(scene);
        ActionWorkflowComponent root = (ActionWorkflowComponent)edits.AddComponent(parent, typeof(ActionWorkflowComponent));
        root.linked = child;
        root.amount = 5;
        ActionWorkflowComponent nested = (ActionWorkflowComponent)edits.AddComponent(child, typeof(ActionWorkflowComponent));
        nested.linked = outside;
        int before = host.interactions.GetHistory().undoCount;

        EditorActionResult duplicated = host.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.C_DUPLICATE_GAME_OBJECT, [EditorObjectReference.Capture(parent)])
        );

        Assert.True(duplicated.succeeded, duplicated.message);
        GameObject copy = Assert.IsType<GameObject>(
            host.interactions.TryResolveIdentity(Assert.Single(duplicated.objects).runtimeIdentity, out var resolved) ? resolved : null
        );
        Assert.NotEqual(parent.identity.persistentID, copy.identity.persistentID);
        Assert.False(copy.isPartOfPrefabInstance);
        Transform copiedChild = Assert.Single(copy.transform.children);
        Assert.NotSame(child.transform, copiedChild);
        Assert.Same(copiedChild.gameObject, copy.GetComponent<ActionWorkflowComponent>().linked);
        Assert.Same(outside, copiedChild.gameObject.GetComponent<ActionWorkflowComponent>().linked);
        Assert.Equal(5, copy.GetComponent<ActionWorkflowComponent>().amount);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.False(copy.isRuntimeValid);
        Assert.True(parent.isRuntimeValid);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
    }

    [Fact]
    public void CopyComponentValuesRequiresTheSameTypeAndUndoesAsOneEntry()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject first = edits!.CreateGameObject(scene);
        GameObject second = edits.CreateGameObject(scene);
        ActionWorkflowComponent source = (ActionWorkflowComponent)edits.AddComponent(first, typeof(ActionWorkflowComponent));
        ActionWorkflowComponent destination = (ActionWorkflowComponent)edits.AddComponent(second, typeof(ActionWorkflowComponent));
        source.amount = 5;
        source.linked = first;
        int before = host.interactions.GetHistory().undoCount;

        EditorActionResult copied = host.interactions.Execute(
            new EditorActionRequest(
                SceneActionIDs.C_COPY_COMPONENT_VALUES,
                [EditorObjectReference.Capture(source), EditorObjectReference.Capture(destination)]
            )
        );

        Assert.True(copied.succeeded, copied.message);
        Assert.Equal("1", copied.values["changed"]);
        Assert.Equal(5, destination.amount);
        Assert.Same(first, destination.linked);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(0, destination.amount);
        Assert.Null(destination.linked);
        EditorActionResult mismatch = host.interactions.Execute(
            new EditorActionRequest(
                SceneActionIDs.C_COPY_COMPONENT_VALUES,
                [EditorObjectReference.Capture(source), EditorObjectReference.Capture(second.transform)]
            )
        );
        Assert.False(mismatch.succeeded);
        Assert.Contains("differs from source type", mismatch.message);
    }

    [Fact]
    public void SetPropertiesAppliesInOrderAsOneEntryAndRollsBackEveryAssignmentOnFailure()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject owner = edits!.CreateGameObject(scene);
        GameObject other = edits.CreateGameObject(scene);
        ActionWorkflowComponent target = (ActionWorkflowComponent)edits.AddComponent(owner, typeof(ActionWorkflowComponent));
        int before = host.interactions.GetHistory().undoCount;

        EditorActionResult applied = host.interactions.Execute(
            host.interactions.CreateRequest(
                SceneActionIDs.C_SET_PROPERTIES,
                new ScenePropertyAssignments
                {
                    assignments =
                    [
                        edits.CreatePropertyAssignment(target, "amount", 9),
                        edits.CreatePropertyAssignment(target, "linked", other)
                    ]
                },
                [EditorObjectReference.Capture(target)]
            )
        );

        Assert.True(applied.succeeded, applied.message);
        Assert.Equal(9, target.amount);
        Assert.Same(other, target.linked);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(0, target.amount);
        Assert.Null(target.linked);

        target.rejectAnswer = true;
        EditorActionResult rejected = host.interactions.Execute(
            host.interactions.CreateRequest(
                SceneActionIDs.C_SET_PROPERTIES,
                new ScenePropertyAssignments
                {
                    assignments =
                    [
                        edits.CreatePropertyAssignment(target, "amount", 7),
                        edits.CreatePropertyAssignment(target, "amount", 42)
                    ]
                },
                [EditorObjectReference.Capture(target)]
            )
        );
        Assert.Equal(EditorActionStatus.Failed, rejected.status);
        Assert.Equal(0, target.amount);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
    }
}
