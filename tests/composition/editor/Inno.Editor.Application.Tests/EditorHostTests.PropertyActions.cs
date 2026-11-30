using System;
using Xunit;
using Inno.Core.Identity;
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
    public void PropertyCandidatesDetachMutableChildrenAndKeepCanonicalReferencesUntilAnActionPublishesThem()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameObject owner = edits!.CreateGameObject(host.session.scenes.LoadNewSceneAdditive());
        ActionWorkflowComponent target = (ActionWorkflowComponent)edits.AddComponent(owner, typeof(ActionWorkflowComponent));
        target.details = new ActionPropertyValue { labels = ["original"], linked = owner };
        int before = host.interactions.GetHistory().undoCount;
        ActionPropertyValue candidate = Assert.IsType<ActionPropertyValue>(edits.CapturePropertyValue(target, "details"));
        candidate.labels.Add("proposed");
        Assert.Equal(["original"], target.details.labels);
        Assert.Same(owner, candidate.linked);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
        ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(target, "details", candidate);
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(target)]
        );
        candidate.labels.Add("changed after capture");
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal(["original", "proposed"], target.details!.labels);
        Assert.Same(owner, target.details.linked);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(["original"], target.details!.labels);
        Assert.Same(owner, target.details.linked);
        Assert.Equal(0, Assert.IsType<int>(edits.CapturePropertyValue(target, "locked")));
        Assert.Throws<InvalidOperationException>(() => edits.CreatePropertyAssignment(target, "locked", 1));
    }

    [Fact]
    public void PropertyCandidatesUseTheSceneOwnerScopeWhenAnotherIdentityDomainIsCurrent()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameObject owner = edits!.CreateGameObject(host.session.scenes.LoadNewSceneAdditive());
        ActionWorkflowComponent target = (ActionWorkflowComponent)edits.AddComponent(owner, typeof(ActionWorkflowComponent));
        target.details = new ActionPropertyValue { labels = ["original"], linked = owner };
        using (new IdentityAllocator().EnterScope())
        {
            ActionPropertyValue candidate = Assert.IsType<ActionPropertyValue>(edits.CapturePropertyValue(target, "details"));
            Assert.Same(owner, candidate.linked);
            ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(target, "details", candidate);
            Assert.NotEmpty(assignment.data);
        }
    }

    [Fact]
    public void ExplicitBatchPropertyActionPreservesEveryUneditedAxisAndOneHistoryEntry()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        Transform first = edits!.CreateGameObject(scene).transform;
        Transform second = edits.CreateGameObject(scene).transform;
        first.localPosition = new Vector3(1, 2, 3);
        second.localPosition = new Vector3(4, 5, 6);
        int before = host.interactions.GetHistory().undoCount;
        // The supplied Y/Z deliberately differ even from the primary target: only X is authorized.
        ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(first, "localPosition", new Vector3(9, 80, 90), "x");
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)]
        );
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal(2, result.objects.Count);
        Assert.Equal(new Vector3(9, 2, 3), first.localPosition);
        Assert.Equal(new Vector3(9, 5, 6), second.localPosition);
        Assert.Equal(before + 1, host.interactions.GetHistory().undoCount);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(new Vector3(1, 2, 3), first.localPosition);
        Assert.Equal(new Vector3(4, 5, 6), second.localPosition);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        Assert.Equal(new Vector3(9, 2, 3), first.localPosition);
        Assert.Equal(new Vector3(9, 5, 6), second.localPosition);
    }

    [Fact]
    public void BatchPropertyActionRejectsAnIncompatibleSecondaryTargetBeforeMutation()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        GameObject owner = edits!.CreateGameObject(scene);
        ActionWorkflowComponent component = (ActionWorkflowComponent)edits.AddComponent(owner, typeof(ActionWorkflowComponent));
        component.amount = 12;
        int before = host.interactions.GetHistory().undoCount;
        ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(component, "amount", 42);
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(component), EditorObjectReference.Capture(owner.transform)]
        );
        Assert.Equal(EditorActionStatus.Unavailable, host.interactions.Execute(request).status);
        Assert.Equal(12, component.amount);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void BatchPropertyActionRollsBackEarlierTargetsWhenALaterSetterRejectsTheValue()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        ActionWorkflowComponent first = (ActionWorkflowComponent)edits!.AddComponent(
            edits.CreateGameObject(scene),
            typeof(ActionWorkflowComponent)
        );
        ActionWorkflowComponent second = (ActionWorkflowComponent)edits.AddComponent(
            edits.CreateGameObject(scene),
            typeof(ActionWorkflowComponent)
        );
        first.amount = 12;
        second.amount = 34;
        second.rejectAnswer = true;
        int before = host.interactions.GetHistory().undoCount;
        ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(first, "amount", 42);
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)]
        );
        EditorActionResult result = host.interactions.Execute(request);
        Assert.Equal(EditorActionStatus.Failed, result.status);
        Assert.Equal(12, first.amount);
        Assert.Equal(34, second.amount);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
        Assert.False(host.interactions.GetHistory().isFaulted);
    }

    [Fact]
    public void BatchPropertyActionValidatesEveryOwnersReferencesBeforeApplyingValues()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneEdits? edits));
        GameScene firstScene = host.session.scenes.LoadNewSceneAdditive();
        GameScene secondScene = host.session.scenes.LoadNewSceneAdditive();
        GameObject firstOwner = edits!.CreateGameObject(firstScene);
        GameObject secondOwner = edits.CreateGameObject(secondScene);
        ActionWorkflowComponent first = (ActionWorkflowComponent)edits.AddComponent(firstOwner, typeof(ActionWorkflowComponent));
        ActionWorkflowComponent second = (ActionWorkflowComponent)edits.AddComponent(secondOwner, typeof(ActionWorkflowComponent));
        int before = host.interactions.GetHistory().undoCount;
        ScenePropertyAssignment assignment = edits.CreatePropertyAssignment(first, "linked", firstOwner);
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.C_SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)]
        );
        EditorActionResult result = host.interactions.Execute(request);
        Assert.False(result.succeeded);
        Assert.Null(first.linked);
        Assert.Null(second.linked);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
    }
}
