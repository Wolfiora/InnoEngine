using System;
using System.Linq;
using System.Threading;
using Xunit;
using Inno.Editor.Application;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Application.Tests;

public sealed partial class EditorHostTests
{
    [Fact]
    public void JsonArgumentsUseDeclaredMetadataAndTheSharedActionHistory()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        GameObject target = host.scenes.LoadNewSceneAdditive().CreateObject();
        EditorActionDescriptor descriptor = Assert.Single(host.interactions.Describe("tests/request"));
        var request = new EditorActionRequest(
            descriptor.action,
            descriptor.argumentContract,
            "\"From JSON\"",
            [EditorObjectReference.Capture(target)],
            expectedGeneration: descriptor.generation
        );
        Assert.Throws<InvalidOperationException>(() => request.ReadArguments());
        Assert.True(host.interactions.Query(request).canExecute);
        Assert.Equal("GameObject", target.name);
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal("From JSON", target.name);
        Assert.True(host.interactions.history.Undo().succeeded);
        Assert.Equal("GameObject", target.name);
        Assert.Equal(1, host.interactions.GetHistory().redoCount);
    }

    [Fact]
    public void JsonArgumentsPreserveMapsBinaryEnumsTypesAndNestedValues()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionDescriptor descriptor = Assert.Single(host.interactions.Describe("tests/json-argument"));
        Assert.Contains(descriptor.parameterContracts, value => value.kind == EditorActionValueKind.Binary);
        var request = new EditorActionRequest(descriptor.action, descriptor.argumentContract, """
            {
              "values": { "value": 42 },
              "data": "AAH/",
              "number": 1.25,
              "visibility": "Serialize, Deserialize",
              "optional": null,
              "type": "5bedee15-de9e-480c-b306-10c9f4df8cbf",
              "child": { "optional": 7 }
            }
            """);
        EditorActionResult result = host.interactions.Execute(request);
        Assert.True(result.succeeded, result.message);
        Assert.Equal("42", result.values["value"]);
        Assert.Equal("0001FF", result.values["data"]);
        Assert.Equal("1.25", result.values["number"]);
        Assert.Equal("Hide", result.values["visibility"]);
        Assert.Equal("null", result.values["optional"]);
        Assert.Equal("7", result.values["child"]);
        Assert.Equal("5bedee15-de9e-480c-b306-10c9f4df8cbf", result.values["type"]);
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void InvalidJsonArgumentsDoNotRunActionsOrCreateHistory()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionDescriptor descriptor = Assert.Single(host.interactions.Describe("tests/json-argument"));
        foreach (string json in new[]
        {
            """{"unknown":1}""",
            """{"number":1,"number":2}""",
            """{"values":{"value":1,"value":2}}""",
            """{"values":{"value":2147483648}}""",
            """{"values":{"value":1.5}}""",
            """{"number":1e999}""",
            """{"number":"1"}""",
            """{"data":"not base64"}""",
            """{"visibility":"4"}""",
            """{"type":"System.String"}""",
            """{"child":{"$type":"System.String"}}""",
            "null",
            "{"
        }) {
            var request = new EditorActionRequest(descriptor.action, descriptor.argumentContract, json);
            Assert.Equal(EditorActionStatus.InvalidArguments, host.interactions.Query(request).status);
            Assert.Equal(EditorActionStatus.InvalidArguments, host.interactions.Execute(request).status);
            Assert.Equal(0, host.interactions.GetHistory().undoCount);
            Assert.Equal(EditorActionStatus.Canceled, host.interactions.Execute(request, new CancellationToken(true)).status);
        }
    }

    [Fact]
    public void JsonRequestsRejectOutputOnlyMembersOversizedValuesAndStaleGenerations()
    {
        using InteractionFixture host = OpenInteractions(CreateOptions());
        EditorActionDescriptor descriptor = Assert.Single(host.interactions.Describe("tests.schema"));
        foreach (string member in new[] { "outputOnly", "transient" })
        {
            var request = new EditorActionRequest(descriptor.action, descriptor.argumentContract, "{\"" + member + "\":\"value\"}");
            Assert.Equal(EditorActionStatus.InvalidArguments, host.interactions.Execute(request).status);
        }
        Assert.Throws<ArgumentException>(
            () => new EditorActionRequest(descriptor.action, descriptor.argumentContract, new string(' ', 1_048_577))
        );
        string deep = string.Concat(Enumerable.Repeat("{\"child\":", 65)) + "null" + new string('}', 65);
        Assert.Equal(
            EditorActionStatus.InvalidArguments,
            host.interactions.Execute(new EditorActionRequest(descriptor.action, descriptor.argumentContract, deep)).status
        );
        var stale = new EditorActionRequest(descriptor.action, descriptor.argumentContract, "{}", expectedGeneration: Guid.NewGuid());
        int before = ActionSchemaArgument.constructionCount;
        Assert.Equal(EditorActionStatus.Conflict, host.interactions.Execute(stale).status);
        Assert.Equal(before, ActionSchemaArgument.constructionCount);
    }
}
