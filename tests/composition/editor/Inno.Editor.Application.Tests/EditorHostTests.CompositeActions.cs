using System.Threading.Tasks;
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
        GameObject parent = host.CreateObject(scene);
        GameObject child = host.CreateObject(parent);
        GameObject outside = host.CreateObject(scene);
        ActionWorkflowComponent root = host.AddElement<ActionWorkflowComponent>(parent, SceneActionIDs.ADD_COMPONENT);
        root.linked = child;
        root.amount = 5;
        ActionWorkflowComponent nested = host.AddElement<ActionWorkflowComponent>(child, SceneActionIDs.ADD_COMPONENT);
        nested.linked = outside;
        int before = host.interactions.GetHistory().undoCount;

        EditorActionResult duplicated = host.interactions.Execute(
            new EditorActionRequest(SceneActionIDs.DUPLICATE_GAME_OBJECT, [EditorObjectReference.Capture(parent)])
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
        GameObject first = host.CreateObject(scene);
        GameObject second = host.CreateObject(scene);
        ActionWorkflowComponent source = host.AddElement<ActionWorkflowComponent>(first, SceneActionIDs.ADD_COMPONENT);
        ActionWorkflowComponent destination = host.AddElement<ActionWorkflowComponent>(second, SceneActionIDs.ADD_COMPONENT);
        source.amount = 5;
        source.linked = first;
        int before = host.interactions.GetHistory().undoCount;

        EditorActionResult copied = host.interactions.Execute(
            new EditorActionRequest(
                SceneActionIDs.COPY_COMPONENT_VALUES,
                [EditorObjectReference.Capture(source), EditorObjectReference.Capture(destination)]
            )
        );

        Assert.True(copied.succeeded, copied.message);
        Assert.Equal("1", copied.values["changed"]);
        Assert.Equal(5, destination.amount);
        Assert.Same(first, destination.linked);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        EditorActionResult unchanged = host.interactions.Execute(
            new EditorActionRequest(
                SceneActionIDs.COPY_COMPONENT_VALUES,
                [EditorObjectReference.Capture(source), EditorObjectReference.Capture(destination)]
            )
        );
        Assert.True(unchanged.succeeded, unchanged.message);
        Assert.Equal("0", unchanged.values["changed"]);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(0, destination.amount);
        Assert.Null(destination.linked);
        EditorActionResult mismatch = host.interactions.Execute(
            new EditorActionRequest(
                SceneActionIDs.COPY_COMPONENT_VALUES,
                [EditorObjectReference.Capture(source), EditorObjectReference.Capture(second.transform)]
            )
        );
        Assert.False(mismatch.succeeded);
        Assert.Contains("differs from source type", mismatch.message);
    }

    [Fact]
    public async Task SetPropertiesAppliesInOrderAsOneEntryAndRollsBackEveryAssignmentOnFailure()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject owner = host.CreateObject(scene);
        GameObject other = host.CreateObject(scene);
        ActionWorkflowComponent target = host.AddElement<ActionWorkflowComponent>(owner, SceneActionIDs.ADD_COMPONENT);
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        int before = host.interactions.GetHistory().undoCount;

        EditorActionResult applied = host.interactions.Execute(
            host.interactions.CreateRequest(
                SceneActionIDs.SET_PROPERTIES,
                new ScenePropertyAssignments
                {
                    assignments =
                    [
                        PropertyAssignment(queries!, reference, "amount", "9"),
                        PropertyAssignment(queries!, reference, "linked", ReferenceJson(EditorObjectReference.Capture(other)))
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

        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        SceneObjectSnapshot snapshot = Assert.IsType<SceneObjectSnapshot>(queries!.FindHierarchyTarget(reference));
        var grouped = new SceneEditBatch(snapshot);
        grouped.SetProperties([PropertyAssignment(queries, reference, "amount", "7")]);
        grouped.SetProperties([PropertyAssignment(queries, reference, "linked", ReferenceJson(EditorObjectReference.Capture(other)))]);
        Assert.True(edits!.Query(grouped).canSubmit);
        Assert.True((await edits.SubmitAsync(grouped)).succeeded);
        Assert.Equal(7, target.amount);
        Assert.Same(other, target.linked);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal(0, target.amount);
        Assert.Null(target.linked);

        var excess = new ScenePropertyAssignment[ScenePropertyAssignments.MAX_ASSIGNMENTS];
        System.Array.Fill(excess, PropertyAssignment(queries, reference, "amount", "9"));
        grouped.SetProperties(excess);
        Assert.Equal(SceneEditStatus.Rejected, edits.Query(grouped).refusal?.status);
        Assert.Equal(SceneEditStatus.Rejected, (await edits.SubmitAsync(grouped)).status);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
        target.rejectAnswer = true;
        var stale = new SceneEditBatch(snapshot);
        ScenePropertyAssignment link = PropertyAssignment(queries, reference, "linked", "null");
        link.expectedJson = ReferenceJson(EditorObjectReference.Capture(other));
        stale.SetProperties([PropertyAssignment(queries, reference, "amount", "42"), link]);
        Assert.Equal(SceneEditStatus.Conflict, (await edits.SubmitAsync(stale)).status);
        Assert.Equal(SceneEditStatus.Conflict, edits.Query(stale).refusal?.status);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);

        EditorActionResult rejected = host.interactions.Execute(
            host.interactions.CreateRequest(
                SceneActionIDs.SET_PROPERTIES,
                new ScenePropertyAssignments
                {
                    assignments =
                    [
                        PropertyAssignment(queries!, reference, "amount", "7"),
                        PropertyAssignment(queries!, reference, "amount", "42")
                    ]
                },
                [EditorObjectReference.Capture(target)]
            )
        );
        Assert.Equal(EditorActionStatus.Fault, rejected.status);
        Assert.Equal(0, target.amount);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
    }
}
