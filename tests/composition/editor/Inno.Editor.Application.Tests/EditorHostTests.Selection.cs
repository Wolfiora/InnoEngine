using System;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void ExplicitSelectionRangesRejectChangedMembershipAndRetiredTargets()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        GameObject first = scene.CreateObject();
        GameObject second = scene.CreateObject();
        GameObject third = scene.CreateObject();
        IEditorInteractionHost actions = host.interactions;
        EditorObjectReference[] targets =
        [
            EditorObjectReference.Capture(first),
            EditorObjectReference.Capture(second),
            EditorObjectReference.Capture(third)
        ];
        Assert.True(actions.Execute(new EditorActionRequest("editor/select", [targets[0]])).succeeded);
        var range = new EditorSelectionRange { anchorIndex = 0, endpointIndex = 2, selectionVersion = actions.GetSelection().version };
        EditorActionRequest request = actions.CreateRequest("editor/select-range", range, targets);
        range.endpointIndex = 1;
        Assert.True(actions.Query(request).canExecute);
        Assert.Single(actions.GetSelection().references);
        Assert.True(actions.Execute(request).succeeded);
        Assert.Equal(targets, actions.GetSelection().references);
        Assert.Equal(targets[2], actions.GetSelection().primaryReference);
        Assert.Equal(EditorActionStatus.Conflict, actions.Execute(request).status);
        Assert.True(actions.Execute(new EditorActionRequest("editor/toggle-selection", [targets[1]])).succeeded);
        Assert.Equal([targets[0], targets[2]], actions.GetSelection().references);
        Assert.Equal(targets[0].runtimeIdentity, actions.GetSelection().anchor);
        Assert.True(actions.Execute(new EditorActionRequest("editor/clear-selection")).succeeded);
        Assert.Empty(actions.GetSelection().references);
        Assert.Equal(0, actions.GetHistory().undoCount);
        range = new EditorSelectionRange { anchorIndex = 0, endpointIndex = 2, selectionVersion = actions.GetSelection().version };
        request = actions.CreateRequest("editor/select-range", range, targets);
        Assert.True(scene.DestroyObject(second));
        Assert.Equal(EditorActionStatus.TargetUnavailable, actions.Execute(request).status);
        Assert.Empty(actions.GetSelection().references);
    }

    [Fact]
    public void SelectionActionsRespectTheCurrentEditingClient()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        GameObject target = host.scenes.LoadNewSceneAdditive().CreateObject();
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        using EditorActionClient client = host.interactions.CreateClient();
        Guid edit = client.BeginEdit("Pending edit").operationID;
        EditorActionResult rejected = host.interactions.Execute(new EditorActionRequest("editor/select", [reference]));
        Assert.Equal(EditorActionStatus.Conflict, rejected.status);
        Assert.Empty(host.interactions.GetSelection().references);
        Assert.True(client.Cancel(edit).succeeded);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/select", [reference])).succeeded);
        Assert.Equal(reference, host.interactions.GetSelection().primaryReference);
    }
}
