using System;
using System.Text.Json;
using Xunit;
using Inno.Core.Diagnostics;
using Inno.Core.Execution;
using Inno.Editor.Application;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

using CoreDiagnostics = Inno.Core.Diagnostics.Diagnostics;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    [Fact]
    public void LogQueryWorksWithoutAConsolePanel()
    {
        using var resources = new LifetimeScope();
        EditorProductSession product = OpenProduct(resources);
        EditorConsole console = resources.Own(new EditorConsole(product.engine.logs, product.engine.diagnostics));
        console.Start();
        EditorInteractionRuntime host = StartInteractions(resources, product, console);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        CoreDiagnostics.Set("Panel-free fixture", [new Diagnostic(DiagnosticSeverity.Error, "LOG_FIXTURE", "Panel-free diagnostic.")]);
        EditorQueryDescriptor descriptor = Assert.Single(host.interactions.DescribeQueries("editor/logs"));
        Assert.Equal("Inno.Editor.Diagnostics", descriptor.source);
        EditorAutomationResponse response = dispatcher.Dispatch(
            Request("query", query: "editor/logs") with
            {
                argumentContract = descriptor.argumentContract,
                arguments = JsonSerializer.SerializeToElement(new { afterSequence = 0L })
            }
        );
        Assert.Equal("Succeeded", response.status);
        Assert.Contains(
            response.data!.Value.EnumerateArray(),
            entry => entry.GetProperty("message").GetString() == "Panel-free diagnostic."
        );
    }

    [Fact]
    public void DiagnosticQueryFiltersBeforePagingAndPreservesPublicationIdentity()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        Guid missing = Guid.NewGuid();
        Guid unrelated = Guid.NewGuid();
        var failure = new Diagnostic("ACTIVATION", "Unavailable constructor service.", DiagnosticSeverity.Error, "Plugin.one")
        {
            origin = new DiagnosticOrigin("Plugin.one", 3, Guid.NewGuid(), [missing], "one", "candidate-three")
        };
        CoreDiagnostics.Set("Activation fixture", [
            new Diagnostic("OTHER", "Unrelated failure.", DiagnosticSeverity.Error)
            {
                origin = new DiagnosticOrigin("Plugin.two", 1, Guid.NewGuid(), [unrelated], "two", "candidate-one")
            },
            failure
        ]);
        EditorDiagnosticSnapshot direct = Assert.Single(host.interactions.GetDiagnosticsForType(missing, count: 1));
        Assert.Equal(failure.id, direct.diagnostic.id);
        var request = new EditorAutomationRequest
        {
            requestID = Guid.NewGuid(),
            sessionID = m_session,
            operation = "query",
            query = "editor/type-diagnostics",
            arguments = JsonSerializer.SerializeToElement(missing),
            count = 1
        };
        EditorAutomationResponse response = dispatcher.Dispatch(request);
        Assert.Equal("Succeeded", response.status);
        JsonElement diagnostic = Assert.Single(response.data!.Value.EnumerateArray()).GetProperty("diagnostic");
        Assert.Equal(failure.id, diagnostic.GetProperty("id").GetGuid());
        Assert.Equal("one", diagnostic.GetProperty("origin").GetProperty("providerID").GetString());
        EditorAutomationResponse empty = dispatcher.Dispatch(request with { requestID = Guid.NewGuid(), offset = 1 });
        Assert.Empty(empty.data!.Value.EnumerateArray());
        Assert.Empty(host.interactions.GetDiagnosticsForType(Guid.NewGuid()));
        CoreDiagnostics.Clear("Activation fixture");
        Assert.Empty(host.interactions.GetDiagnosticsForType(missing));
        Assert.Equal("candidate-three", direct.diagnostic.origin!.inputID);
    }
}
