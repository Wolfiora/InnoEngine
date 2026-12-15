using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public void PropertySnapshotsDetachMutableChildrenAndReferencesUntilAnActionPublishesThem()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameObject owner = host.CreateObject(host.scenes.LoadNewSceneAdditive());
        ActionWorkflowComponent target = host.AddElement<ActionWorkflowComponent>(owner, SceneActionIDs.ADD_COMPONENT);
        target.details = new ActionPropertyValue { labels = ["original"], linked = owner };
        int before = host.interactions.GetHistory().undoCount;
        EditorObjectReference reference = EditorObjectReference.Capture(target);
        JsonObject candidate = Assert.IsType<JsonObject>(
            JsonNode.Parse(queries!.GetProperties(reference).Single(item => item.inspection.name == "details").json!)
        );
        JsonArray labels = Assert.IsType<JsonArray>(candidate["labels"]);
        labels.Add("proposed");
        Assert.Equal(["original"], target.details.labels);
        Assert.Equal(ReferenceJson(EditorObjectReference.Capture(owner)), candidate["linked"]!.ToJsonString());
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
        ScenePropertyAssignment assignment = PropertyAssignment(queries, reference, "details", candidate.ToJsonString());
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(target)]
        );
        labels.Add("changed after capture");
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal(["original", "proposed"], target.details!.labels);
        Assert.Same(owner, target.details.linked);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(["original"], target.details!.labels);
        Assert.Same(owner, target.details.linked);
        Assert.Equal("0", queries.GetProperties(reference).Single(item => item.inspection.name == "locked").json);
        Assert.False(
            host.interactions.Execute(
                host.interactions.CreateRequest(
                    SceneActionIDs.SET_PROPERTY,
                    PropertyAssignment(queries, reference, "locked", "1"),
                    [reference]
                )
            ).succeeded
        );
    }

    [Fact]
    public void ExplicitBatchPropertyActionPreservesEveryUneditedAxisAndOneHistoryEntry()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        Transform first = host.CreateObject(scene).transform;
        Transform second = host.CreateObject(scene).transform;
        first.localPosition = new Vector3(1, 2, 3);
        second.localPosition = new Vector3(4, 5, 6);
        int before = host.interactions.GetHistory().undoCount;
        // The supplied Y/Z deliberately differ even from the primary target: only X is authorized.
        ScenePropertyAssignment assignment = PropertyAssignment(
            queries!,
            EditorObjectReference.Capture(first),
            "localPosition",
            """{"x":9,"y":80,"z":90}""",
            "x"
        );
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.SET_PROPERTY,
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
    public void BatchPropertyActionRollsBackEarlierTargetsWhenALaterSetterRejectsTheValue()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.scenes.LoadNewSceneAdditive();
        ActionWorkflowComponent first = host.AddElement<ActionWorkflowComponent>(host.CreateObject(scene), SceneActionIDs.ADD_COMPONENT);
        ActionWorkflowComponent second = host.AddElement<ActionWorkflowComponent>(host.CreateObject(scene), SceneActionIDs.ADD_COMPONENT);
        first.amount = 12;
        second.amount = 34;
        second.rejectAnswer = true;
        int before = host.interactions.GetHistory().undoCount;
        ScenePropertyAssignment assignment = PropertyAssignment(queries!, EditorObjectReference.Capture(first), "amount", "42");
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)]
        );
        EditorActionResult result = host.interactions.Execute(request);
        Assert.Equal(EditorActionStatus.Fault, result.status);
        Assert.Equal(12, first.amount);
        Assert.Equal(34, second.amount);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
        Assert.False(host.interactions.GetHistory().isFaulted);
    }

    [Fact]
    public void BatchPropertyActionValidatesEveryOwnersReferencesBeforeApplyingValues()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene firstScene = host.scenes.LoadNewSceneAdditive();
        GameScene secondScene = host.scenes.LoadNewSceneAdditive();
        GameObject firstOwner = host.CreateObject(firstScene);
        GameObject secondOwner = host.CreateObject(secondScene);
        ActionWorkflowComponent first = host.AddElement<ActionWorkflowComponent>(firstOwner, SceneActionIDs.ADD_COMPONENT);
        ActionWorkflowComponent second = host.AddElement<ActionWorkflowComponent>(secondOwner, SceneActionIDs.ADD_COMPONENT);
        int before = host.interactions.GetHistory().undoCount;
        ScenePropertyAssignment assignment = PropertyAssignment(
            queries!,
            EditorObjectReference.Capture(first),
            "linked",
            ReferenceJson(EditorObjectReference.Capture(firstOwner))
        );
        EditorActionRequest request = host.interactions.CreateRequest(
            SceneActionIDs.SET_PROPERTY,
            assignment,
            [EditorObjectReference.Capture(first), EditorObjectReference.Capture(second)]
        );
        EditorActionResult result = host.interactions.Execute(request);
        Assert.False(result.succeeded);
        Assert.Null(first.linked);
        Assert.Null(second.linked);
        Assert.Equal(before, host.interactions.GetHistory().undoCount);
    }

    private static ScenePropertyAssignment PropertyAssignment(
        SceneQueries queries,
        EditorObjectReference target,
        string property,
        string json,
        string? componentName = null
    ) => new()
    {
        property = property,
        valueContract = queries.GetProperties(target).Single(item => item.inspection.name == property).contracts[0].contract,
        componentName = componentName,
        json = json
    };

    private static string ReferenceJson(EditorObjectReference reference)
        => JsonSerializer.Serialize(
            FormattableString.Invariant(
                $"scene/{reference.runtimeIdentity.domainID.value}/{reference.runtimeIdentity.runtimeID}/{reference.persistentID:D}"
            )
        );
}
