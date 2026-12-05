using System;
using System.Text.Json;
using Xunit;
using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;

namespace Inno.Editor.Automation.Tests;

public sealed partial class AutomationTests
{
    [Fact]
    public void ProtocolDiscoversPanelsAndObservesTheirSharedVisibilityLifecycle()
    {
        using var resources = new LifetimeScope();
        EditorInteractionRuntime host = OpenInteractions(resources);
        using var dispatcher = new EditorAutomationDispatcher(m_session, host.interactions);
        EditorAutomationResponse initial = dispatcher.Dispatch(Request("query", query: "editor/panels"));
        Assert.Equal("Succeeded", initial.status);
        JsonElement before = Assert.Single(
            initial.data!.Value.EnumerateArray(),
            value => value.GetProperty("id").GetString() == "tests.automation-panel"
        );
        Assert.False(before.GetProperty("isOpen").GetBoolean());
        using JsonDocument argument = JsonDocument.Parse("\"tests.automation-panel\"");
        foreach (string action in new[] { "editor/open-panel", "editor/close-panel" })
        {
            EditorActionDescriptor declaration = Assert.Single(host.interactions.Describe(action));
            EditorAutomationResponse changed = dispatcher.Dispatch(new EditorAutomationRequest
            {
                requestID = Guid.NewGuid(),
                sessionID = m_session,
                operation = "execute",
                action = action,
                argumentContract = declaration.argumentContract,
                arguments = argument.RootElement.Clone()
            });
            Assert.Equal("Succeeded", changed.status);
            EditorAutomationResponse state = dispatcher.Dispatch(Request("query", query: "editor/panels"));
            JsonElement panel = Assert.Single(
                state.data!.Value.EnumerateArray(),
                value => value.GetProperty("id").GetString() == "tests.automation-panel"
            );
            Assert.Equal(action == "editor/open-panel", panel.GetProperty("isOpen").GetBoolean());
            Assert.Equal(action == "editor/close-panel", panel.GetProperty("isClosing").GetBoolean());
            host.Update(new EditorFrame(0.01f, 0.01f, true));
            host.Flush();
        }
        Assert.False(before.GetProperty("isOpen").GetBoolean());
        Assert.False(Assert.Single(host.interactions.GetPanels(), value => value.id == "tests.automation-panel").isClosing);
        Assert.Equal(0, host.interactions.GetHistory().undoCount);
    }
}
