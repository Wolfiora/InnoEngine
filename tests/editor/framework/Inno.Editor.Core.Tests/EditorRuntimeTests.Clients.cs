using System;
using Xunit;
using Inno.Core.Events;
using Inno.Core.Execution;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void CatalogReplacementCancelsPendingEditsBeforeReplacingHistoryHandlers()
    {
        using EditorActionClient client = m_runtime.interactions.CreateClient();
        Guid operation = client.BeginEdit("Old generation edit").operationID;
        Assert.True(client.Update(operation, new EditorActionRequest("tests/owned-history")).succeeded);
        Assert.Equal(1, NeutralHistoryHandler.value);
        m_types.Rebuild();
        _ = m_runtime.interactions.Describe();
        Assert.Equal(0, NeutralHistoryHandler.value);
        Assert.Equal(0, m_runtime.interactions.GetHistory().transactionDepth);
        Assert.Equal(EditorActionStatus.TargetUnavailable, client.Commit(operation).status);
        Assert.True(client.Execute(new EditorActionRequest("tests/owned-history")).succeeded);
    }

    [Fact]
    public void FailedRollbackRetainsTheClientAndHistoryUntilAnExplicitRetry()
    {
        using EditorActionClient client = m_runtime.interactions.CreateClient();
        Guid operation = client.BeginEdit("Blocked rollback").operationID;
        Assert.True(client.Update(operation, new EditorActionRequest("tests/owned-history")).succeeded);
        NeutralHistoryHandler.rejectUndo = true;
        try
        {
            Assert.False(client.Cancel(operation).succeeded);
            Assert.Throws<RetirementPendingException>(client.Dispose);
            Assert.Equal(1, NeutralHistoryHandler.value);
            Assert.Equal(EditorActionStatus.Running, client.GetOperation(operation).status);
            EditorActionResult conflict = m_runtime.interactions.Execute(new EditorActionRequest("tests/owned-history"));
            Assert.Equal(EditorActionStatus.Conflict, conflict.status);
            Assert.Throws<RetirementPendingException>(m_runtime.Dispose);
            Assert.Equal(0, TestModule.stopCount);
        }
        finally
        {
            NeutralHistoryHandler.rejectUndo = false;
        }
        client.Dispose();
        Assert.Equal(0, NeutralHistoryHandler.value);
        m_runtime.Dispose();
        Assert.Equal(1, TestModule.stopCount);
    }

    [Fact]
    public void CompletionObserversCannotFinishTheSurroundingClientEdit()
    {
        using EditorActionClient client = m_runtime.interactions.CreateClient();
        Guid operation = client.BeginEdit("Observed edit").operationID;
        using EventHub events = m_runtime.interactions.events.CreateHub();
        EditorActionResult? nested = null;
        EditorActionResult? nestedUpdate = null;
        events.Listen<EditorActionCompletedEvent>(_ =>
        {
            nested = client.Commit(operation);
            nestedUpdate = client.Update(operation, new EditorActionRequest("tests/owned-history"));
        });
        Assert.True(client.Update(operation, new EditorActionRequest("tests/owned-history")).succeeded);
        Assert.Equal(EditorActionStatus.Conflict, nested!.status);
        Assert.Equal(EditorActionStatus.Conflict, nestedUpdate!.status);
        Assert.Equal(1, NeutralHistoryHandler.value);
        Assert.Equal(EditorActionStatus.Running, client.GetOperation(operation).status);
        Assert.True(client.Commit(operation).succeeded);
        Assert.Equal(1, m_runtime.interactions.GetHistory().undoCount);
    }
}
