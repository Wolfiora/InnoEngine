using System;
using System.Text.Json;
using Xunit;
using Inno.Core.Execution;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    [Fact]
    public void EmptyAuthoredDescriptionsFallBackToTheNormalizedTypeSummary()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        EditorAutomationResponse described = dispatcher.Dispatch(Request("queries"));
        Assert.Equal("Succeeded", described.status);

        string Description(string query)
            => System.Linq.Enumerable.Single(
                described.data!.Value.EnumerateArray(),
                value => value.GetProperty("query").GetString() == query
            ).GetProperty("description").GetString()!;

        Assert.Equal("Reports the AutomationQuery probe count from compiler XML.", Description("tests.automation-summary-query"));
        Assert.Equal("Uses the authored description.", Description("tests.automation-authored-query"));
        Assert.Equal(string.Empty, Description("tests.automation-undocumented-query"));
        EditorQueryDescriptor descriptor = Assert.Single(host.interactions.DescribeQueries("tests.automation-summary-query"));
        Assert.Equal("Reports the AutomationQuery probe count from compiler XML.", descriptor.description);
    }

    [Fact]
    public void ExtensionDeclaredQueriesAreDescribedAndCapturedThroughTheSharedCatalog()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        EditorAutomationResponse described = dispatcher.Dispatch(Request("queries"));
        Assert.Equal("Succeeded", described.status);
        string[] declared = [.. System.Linq.Enumerable.Select(
            described.data!.Value.EnumerateArray(),
            static value => value.GetProperty("query").GetString()!
        )];
        Assert.Contains("tests.automation-query", declared);
        Assert.Contains("scene/objects", declared);
        Assert.Contains("editor/history", declared);
        JsonElement probe = System.Linq.Enumerable.Single(
            described.data!.Value.EnumerateArray(),
            static value => value.GetProperty("query").GetString() == "tests.automation-query"
        );
        Assert.Equal("Lists labeled probe entries for automation tests.", probe.GetProperty("description").GetString());
        EditorAutomationResponse actions = dispatcher.Dispatch(Request("actions"));
        JsonElement rename = System.Linq.Enumerable.Single(
            actions.data!.Value.EnumerateArray(),
            static value => value.GetProperty("action").GetString() == SceneActionIDs.RENAME
        );
        Assert.Equal("Renames the target scene or game object.", rename.GetProperty("description").GetString());
        EditorQueryDescriptor descriptor = Assert.Single(host.interactions.DescribeQueries("tests.automation-query"));
        Assert.Equal(typeof(AutomationQuery).Assembly.GetName().Name, descriptor.source);
        Assert.EndsWith("/System.String", descriptor.argumentContract, StringComparison.Ordinal);

        var request = new EditorAutomationRequest
        {
            requestID = Guid.NewGuid(),
            sessionID = m_session,
            operation = "query",
            query = "tests.automation-query",
            arguments = JsonSerializer.SerializeToElement("probe"),
            offset = 1,
            count = 5,
            expectedGeneration = Guid.NewGuid()
        };
        Assert.Equal("Conflict", dispatcher.Dispatch(request).status);
        request.requestID = Guid.NewGuid();
        request.expectedGeneration = descriptor.generation;
        EditorAutomationResponse captured = dispatcher.Dispatch(request);
        Assert.Equal("Succeeded", captured.status);
        JsonElement[] entries = [.. captured.data!.Value.EnumerateArray()];
        Assert.Equal(2, entries.Length);
        Assert.Equal("probe:1:0", entries[0].GetProperty("label").GetString());
        Assert.Equal(2, entries[1].GetProperty("index").GetInt32());

        EditorQueryResult direct = host.interactions.CaptureQuery(
            new EditorQueryRequest("tests.automation-query", argumentJson: "\"ui\"", count: 1)
        );
        Assert.True(direct.succeeded);
        Assert.Equal("ui:0:0", Assert.Single((System.Collections.Generic.IReadOnlyList<AutomationQueryEntry>)direct.value!).label);

        Assert.Equal("InvalidArguments", dispatcher.Dispatch(Request("query", query: "tests.automation-query")).status);
        Assert.Equal("NotFound", dispatcher.Dispatch(Request("query", query: "tests.undeclared")).status);
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void OperationQueryShowsAnotherClientsPendingEditUntilItsOwnerCancels()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var owner = new EditorAutomationDispatcher(m_session, host.interactions);
        using var observer = new EditorAutomationDispatcher(m_session, host.interactions);
        Assert.Empty(observer.Dispatch(Request("query", query: "editor/operations")).data!.Value.EnumerateArray());
        Guid operation = owner.Dispatch(Request("begin", name: "Observed edit")).data!.Value.GetProperty("operationID").GetGuid();
        JsonElement pending = Assert.Single(observer.Dispatch(Request("query", query: "editor/operations")).data!.Value.EnumerateArray());
        Assert.Equal(operation, pending.GetProperty("operationID").GetGuid());
        Assert.Equal("Observed edit", pending.GetProperty("name").GetString());
        EditorAutomationResponse foreign = observer.Dispatch(new EditorAutomationRequest
        {
            requestID = Guid.NewGuid(),
            sessionID = m_session,
            operation = "cancel",
            operationID = operation
        });
        Assert.NotEqual("Succeeded", foreign.status);
        Assert.Single(observer.Dispatch(Request("query", query: "editor/operations")).data!.Value.EnumerateArray());
        EditorAutomationResponse canceled = owner.Dispatch(new EditorAutomationRequest
        {
            requestID = Guid.NewGuid(),
            sessionID = m_session,
            operation = "cancel",
            operationID = operation
        });
        Assert.Equal("Succeeded", canceled.status);
        Assert.Empty(observer.Dispatch(Request("query", query: "editor/operations")).data!.Value.EnumerateArray());
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }

    [Fact]
    public void OperationQueryShowsPresentationEditAndRetiresItWhenItsClientCloses()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var observer = new EditorAutomationDispatcher(m_session, host.interactions);
        EditorActionClient presentation = host.interactions.CreateClient();
        Assert.Equal(EditorActionStatus.Running, presentation.BeginEdit("Drag Transform").status);
        JsonElement pending = Assert.Single(
            observer.Dispatch(Request("query", query: "editor/operations")).data!.Value.EnumerateArray()
        );
        Assert.Equal("Drag Transform", pending.GetProperty("name").GetString());
        Assert.NotEqual(Guid.Empty, pending.GetProperty("clientID").GetGuid());
        presentation.Dispose();
        Assert.Empty(observer.Dispatch(Request("query", query: "editor/operations")).data!.Value.EnumerateArray());
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }
}
