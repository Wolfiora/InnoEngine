using System;
using System.Linq;
using System.Text.Json;
using Xunit;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void PropertyQueriesPreserveAssetOwnershipAndReportUnsupportedValuesIndividually()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        AssetSourceStore sources = host.project.assets.CreateSourceStore();
        AssetPath path = AssetPath.Project("Referenced.txt");
        sources.Save(path, "Referenced content"u8.ToArray(), null);
        host.project.assets.Rescan();
        _ = host.project.assets.Import(path);
        TextAsset text = host.project.assets.Load<TextAsset>(path);
        PropertyQueryComponent component = host.session.scenes.LoadNewSceneAdditive().CreateObject().AddComponent<PropertyQueryComponent>();
        component.text = text;
        component.recursive = new JsonArgument();
        component.recursive.child = component.recursive;
        EditorObjectReference reference = EditorObjectReference.Capture(component);
        ScenePropertySnapshot[] captured = queries!.GetProperties(reference).ToArray();
        Assert.DoesNotContain(captured, item => item.inspection.name == "hidden");
        ScenePropertySnapshot recursive = captured.Single(item => item.inspection.name == "recursive");
        Assert.Null(recursive.json);
        Assert.Contains("cycles", recursive.unavailableReason);
        ScenePropertySnapshot asset = captured.Single(item => item.inspection.name == "text");
        Assert.Equal(EditorActionValueKind.Reference, asset.contracts[0].kind);
        Assert.Contains("asset/", asset.json);
        Assert.Equal(string.Empty, asset.unavailableReason);
        component.recursive = null;
        var assignment = new ScenePropertyAssignment { property = "text", valueContract = asset.contracts[0].contract, json = "null" };
        EditorActionResult cleared = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [reference])
        );
        Assert.True(cleared.succeeded, cleared.message);
        Assert.Null(component.text);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Same(text, component.text);
        component.text = null;
        assignment.json = asset.json;
        EditorActionResult restored = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [reference])
        );
        Assert.True(restored.succeeded, restored.message);
        Assert.Same(text, component.text);
        ScenePropertySnapshot price = captured.Single(item => item.inspection.name == "price");
        var numeric = new ScenePropertyAssignment { property = "price", valueContract = price.contracts[0].contract, json = "1e2" };
        EditorActionResult updated = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, numeric, [reference])
        );
        Assert.True(updated.succeeded, updated.message);
        Assert.Equal(100m, component.price);
    }

    [Fact]
    public void PropertyQueriesListConditionallyHiddenPropertiesWithTheirPrerequisites()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        PropertyQueryComponent component = host.session.scenes.LoadNewSceneAdditive().CreateObject().AddComponent<PropertyQueryComponent>();
        EditorObjectReference reference = EditorObjectReference.Capture(component);
        ScenePropertySnapshot detail = queries!.GetProperties(reference).Single(item => item.inspection.name == "detail");
        Assert.False(detail.inspection.isVisible);
        Assert.Equal(["advanced"], detail.inspection.conditionMembers);
        Assert.Empty(queries.GetProperties(reference).Single(item => item.inspection.name == "advanced").inspection.conditionMembers);
        var assignment = new ScenePropertyAssignment { property = "detail", valueContract = detail.contracts[0].contract, json = "7" };
        EditorActionResult hidden = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [reference])
        );
        Assert.False(hidden.succeeded);
        Assert.Contains("'advanced'", hidden.message);
        Assert.Equal(0, component.detail);
        ScenePropertySnapshot advanced = queries.GetProperties(reference).Single(item => item.inspection.name == "advanced");
        var prerequisite = new ScenePropertyAssignment
        {
            property = "advanced",
            valueContract = advanced.contracts[0].contract,
            json = "true"
        };
        Assert.True(
            host.interactions.Execute(host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, prerequisite, [reference])).succeeded
        );
        Assert.True(queries.GetProperties(reference).Single(item => item.inspection.name == "detail").inspection.isVisible);
        EditorActionResult shown = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [reference])
        );
        Assert.True(shown.succeeded, shown.message);
        Assert.Equal(7, component.detail);
    }

    [Fact]
    public void MismatchedTargetsReportTheReceivedAndDeclaredContracts()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        _ = host.session.scenes.LoadNewSceneAdditive();
        EditorObjectReference scene = Assert.Single(queries!.GetScenes()).reference;
        EditorActionResult result = host.interactions.Execute(new EditorActionRequest(SceneActionIDs.C_SET_PROPERTY, [scene]));
        Assert.Equal(EditorActionStatus.InvalidArguments, result.status);
        Assert.Contains("Received target GameScene", result.message);
        Assert.Contains("argument none", result.message);
        Assert.Contains("argument Inno.Editor.Scene/Inno.Editor.Scene.ScenePropertyAssignment", result.message);
        Assert.Equal(EditorActionStatus.NotFound, host.interactions.Execute(new EditorActionRequest("scene/unknown-action")).status);
    }

    [Fact]
    public void StructuredSceneWorkflowCreatesEditsAndRestoresOneHistoryEntryWithOriginalIdentities()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Create configured component").operationID;
        EditorActionResult created = client.Update(
            operation,
            new EditorActionRequest(SceneActionIDs.C_CREATE_GAME_OBJECT, [Assert.Single(queries!.GetScenes()).reference])
        );
        Assert.True(created.succeeded, created.message);
        EditorObjectReference owner = Assert.Single(created.objects);
        SceneTypeSnapshot type = Assert.Single(
            queries.GetTypes(SceneObjectKind.Component).Where(item => item.name == typeof(ActionWorkflowComponent).FullName)
        );
        EditorActionDescriptor add = Assert.Single(host.interactions.Describe(SceneActionIDs.C_ADD_COMPONENT));
        EditorActionResult added = client.Update(
            operation,
            new EditorActionRequest(add.action, add.argumentContract, "\"" + type.typeID + "\"", [owner])
        );
        Assert.True(added.succeeded, added.message);
        EditorObjectReference component = Assert.Single(added.objects);
        ScenePropertySnapshot amount = queries.GetProperties(component).Single(item => item.inspection.name == "amount");
        Assert.Equal("0", amount.json);
        Assert.Equal(0, amount.inspection.minimum);
        Assert.Equal(100, amount.inspection.maximum);
        Assert.False(amount.inspection.isReadOnly);
        EditorActionDescriptor set = Assert.Single(host.interactions.Describe(SceneActionIDs.C_SET_PROPERTY));
        string json = "{\"property\":\"amount\",\"valueContract\":" + JsonSerializer.Serialize(amount.contracts[0].contract)
                      + ",\"json\":\"42\"}";
        EditorActionResult changed = client.Update(operation, new EditorActionRequest(set.action, set.argumentContract, json, [component]));
        Assert.True(changed.succeeded, changed.message);
        Assert.True(client.Commit(operation).succeeded);
        Assert.Equal(1, host.interactions.GetHistory().undoCount);
        Assert.Equal("42", queries.GetProperties(component).Single(item => item.inspection.name == "amount").json);
        Assert.Equal("0", amount.json);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Empty(scene.GetObjects());
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/redo")).succeeded);
        GameObject restored = Assert.Single(scene.GetObjects());
        Assert.Equal(owner.persistentID, restored.identity.persistentID);
        ActionWorkflowComponent restoredComponent = restored.GetComponent<ActionWorkflowComponent>();
        Assert.Equal(component.persistentID, restoredComponent.identity.persistentID);
        Assert.Equal(42, restoredComponent.amount);
    }

    [Fact]
    public void PropertyJsonRetainsCanonicalNestedReferencesAndRejectsForeignAndStaleReferences()
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        GameObject owner = scene.CreateObject();
        GameObject linked = scene.CreateObject("Linked");
        ActionWorkflowComponent component = owner.AddComponent<ActionWorkflowComponent>();
        component.linked = linked;
        component.details = new ActionPropertyValue { labels = ["before"], linked = linked };
        EditorObjectReference reference = EditorObjectReference.Capture(component);
        ScenePropertySnapshot details = queries!.GetProperties(reference).Single(item => item.inspection.name == "details");
        Assert.Equal(string.Empty, details.unavailableReason);
        Assert.Contains("scene/", details.json);
        Assert.True(queries.GetProperties(reference).Single(item => item.inspection.name == "locked").inspection.isReadOnly);
        var assignment = new ScenePropertyAssignment
        {
            property = "details",
            valueContract = details.contracts[0].contract,
            json = details.json!.Replace("before", "after", StringComparison.Ordinal)
        };
        EditorActionResult result = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [reference])
        );
        Assert.True(result.succeeded, result.message);
        Assert.Equal(["after"], component.details!.labels);
        Assert.Same(linked, component.details.linked);
        Assert.True(host.interactions.Execute(new EditorActionRequest("editor/undo")).succeeded);
        Assert.Equal(["before"], component.details!.labels);
        Assert.Same(linked, component.details.linked);
        GameScene other = host.session.scenes.LoadNewSceneAdditive();
        ActionWorkflowComponent foreignOwner = other.CreateObject().AddComponent<ActionWorkflowComponent>();
        EditorActionResult foreign = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [EditorObjectReference.Capture(foreignOwner)])
        );
        Assert.False(foreign.succeeded);
        Assert.Null(foreignOwner.details);
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
        Assert.True(scene.DestroyObject(linked));
        EditorActionResult stale = host.interactions.Execute(
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [reference])
        );
        Assert.False(stale.succeeded);
        Assert.Equal(["before"], component.details!.labels);
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }

    [Theory]
    [InlineData("101")]
    [InlineData("\"wrong type\"")]
    [InlineData("null")]
    [InlineData("{")]
    public void InvalidStructuredPropertyCancelsEarlierClientEdits(string value)
    {
        using EditorHost host = EditorHost.Open(CreateOptions());
        Assert.True(host.interactions.TryGetModule(out SceneQueries? queries));
        GameScene scene = host.session.scenes.LoadNewSceneAdditive();
        GameObject owner = scene.CreateObject();
        ActionWorkflowComponent component = owner.AddComponent<ActionWorkflowComponent>();
        EditorObjectReference reference = EditorObjectReference.Capture(component);
        ScenePropertySnapshot amount = queries!.GetProperties(reference).Single(item => item.inspection.name == "amount");
        using EditorActionClient client = host.interactions.CreateClient();
        Guid operation = client.BeginEdit("Invalid compound change").operationID;
        EditorActionRequest rename = host.interactions.CreateRequest(
            SceneActionIDs.C_RENAME,
            "Changed",
            [EditorObjectReference.Capture(owner)]
        );
        Assert.True(client.Update(operation, rename).succeeded);
        var assignment = new ScenePropertyAssignment { property = "amount", valueContract = amount.contracts[0].contract, json = value };
        EditorActionResult result = client.Update(
            operation,
            host.interactions.CreateRequest(SceneActionIDs.C_SET_PROPERTY, assignment, [reference])
        );
        Assert.False(result.succeeded);
        Assert.Equal("GameObject", owner.name);
        Assert.Equal(0, component.amount);
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }
}
