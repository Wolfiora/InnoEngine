using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;
using Inno.Core.Events;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void ActionResultsCopyNamedValuesAndExposeNoWritableDictionary()
    {
        var supplied = new Dictionary<string, string> { ["nodeID"] = "created" };
        EditorActionResult result = EditorActionResult.SuccessWithValues(supplied);
        supplied["nodeID"] = "changed";
        supplied.Clear();
        Assert.Equal("created", result.values["nodeID"]);
        IDictionary<string, string> values = Assert.IsAssignableFrom<IDictionary<string, string>>(result.values);
        Assert.Throws<NotSupportedException>(() => values.Add("other", "value"));
        Assert.Throws<ArgumentException>(
            () => EditorActionResult.SuccessWithValues(new Dictionary<string, string> { [" "] = "value" })
        );
        Assert.Throws<ArgumentNullException>(
            () => EditorActionResult.SuccessWithValues(new Dictionary<string, string> { ["key"] = null! })
        );
    }

    [Theory]
    [InlineData(false, EditorActionStatus.Failed)]
    [InlineData(true, EditorActionStatus.Canceled)]
    public void PresentationPreparationFailuresReturnTypedResultsWithoutExecuting(
        bool canceled,
        EditorActionStatus expected
    ) {
        using EventHub operations = m_runtime.interactions.events.CreateHub();
        operations.Listen<EditorOperationPreparingEvent>(_ =>
        {
            if (canceled)
            {
                throw new OperationCanceledException("Preparation canceled.");
            }
            throw new InvalidOperationException("Pending edit cannot finish.");
        });
        EditorActionResult result = m_runtime.interactions.For("tests/global").Execute("tests.deferred");
        Assert.Equal(expected, result.status);
        Assert.NotNull(result.diagnostic);
        Assert.Equal(0, DeferredAction.executeCount);
    }

    [Fact]
    public void PresentationPreparationPinsTheGenerationWhileFinishingItsClients()
    {
        EditorActionDescriptor before = Assert.Single(m_runtime.interactions.Describe("tests.deferred"));
        using EventHub operations = m_runtime.interactions.events.CreateHub();
        using (operations.Listen<EditorOperationPreparingEvent>(_ => m_types.Rebuild()))
        {
            EditorActionResult result = m_runtime.interactions.For("tests/global").Execute("tests.deferred");
            Assert.Equal(EditorActionStatus.Failed, result.status);
        }
        Assert.Equal(before.generation, Assert.Single(m_runtime.interactions.Describe("tests.deferred")).generation);
        Assert.Equal(0, DeferredAction.executeCount);
        Assert.True(m_runtime.interactions.Execute(new EditorActionRequest("tests.deferred")).succeeded);
    }

    [Fact]
    public void TargetsAreRevalidatedAfterPendingPresentationEditsComplete()
    {
        var target = new SelectionQueueTarget();
        Assert.True(m_identities.Register(target));
        using EventHub operations = m_runtime.interactions.events.CreateHub();
        operations.Listen<EditorOperationPreparingEvent>(_ => m_identities.Unregister(target));
        EditorActionResult result = m_runtime.interactions.For("tests/global", target).Execute("editor/select");
        Assert.Equal(EditorActionStatus.TargetUnavailable, result.status);
        Assert.Null(m_runtime.interactions.selection.selectedTarget);
    }

    [Fact]
    public void ReentrantGenerationReplacementCannotRetireAnExecutingAction()
    {
        IEditorActions actions = m_runtime.interactions;
        EditorActionDescriptor before = Assert.Single(actions.Describe("tests.rebuild-during-action"));
        EditorActionResult result = actions.Execute(new EditorActionRequest(before.action));
        Assert.Equal(EditorActionStatus.Failed, result.status);
        Assert.Equal(before.generation, Assert.Single(actions.Describe(before.action)).generation);
        Assert.True(actions.Execute(new EditorActionRequest("tests.deferred")).succeeded);
    }

    [Fact]
    public void ExplicitArgumentContractsAllowIntentionalOverloads()
    {
        Assert.Equal(3, m_runtime.interactions.Describe("tests.overload").Count);
        EditorInteraction interaction = m_runtime.interactions.For("tests/global");
        Assert.Equal("prompt implementation", interaction.Execute("tests.overload").message);
        Assert.Equal("text implementation", interaction.Execute("tests.overload", "value").message);
        Assert.Equal("number implementation", interaction.Execute("tests.overload", 42).message);
        Assert.Equal(EditorActionStatus.InvalidArguments, interaction.Execute("tests.overload", true).status);
    }

    [Fact]
    public void CatalogSnapshotsRemainReadableAndOldGenerationRequestsAreRejected()
    {
        IEditorActions actions = m_runtime.interactions;
        EditorActionDescriptor before = Assert.Single(actions.Describe("tests.deferred"));
        var request = new EditorActionRequest(before.action, expectedGeneration: before.generation);
        Assert.True(actions.Query(request).canExecute);
        m_types.Rebuild();
        EditorActionDescriptor after = Assert.Single(actions.Describe("tests.deferred"));
        Assert.NotEqual(before.generation, after.generation);
        Assert.Equal("tests.deferred", before.action);
        Assert.Equal(EditorActionStatus.Conflict, actions.Query(request).status);
        Assert.Equal(EditorActionStatus.Conflict, actions.Execute(request).status);
        Assert.Equal(0, DeferredAction.executeCount);
        Assert.True(actions.Execute(new EditorActionRequest(after.action, expectedGeneration: after.generation)).succeeded);
        Assert.Equal(1, DeferredAction.executeCount);
    }

    [Fact]
    public void EqualContributionsAreRejectedWithBothSources()
    {
        EditorInteraction interaction = m_runtime.interactions.For("tests/global", 42);
        Assert.False(interaction.Query("tests.conflict").canExecute);
        EditorActionResult result = interaction.Execute("tests.conflict");
        Assert.Equal(EditorActionStatus.Conflict, result.status);
        Assert.Contains(typeof(ConflictingAction).FullName!, result.message);
        Assert.Contains(typeof(OtherConflictingAction).FullName!, result.message);
        Assert.Contains(typeof(ConflictingAction).Assembly.GetName().Name!, result.message);
        Assert.Equal("tests.conflict", result.diagnostic!.semanticID);
    }

    [Fact]
    public void ExecutionDoesNotRequireVisualPlacement()
    {
        EditorInteraction interaction = m_runtime.interactions.For("tests/global");
        Assert.False(interaction.Describe("tests.result", "ok").isVisible);
        Assert.True(interaction.Execute("tests.result", "ok").succeeded);
    }

    [Theory]
    [InlineData("cancel", EditorActionStatus.Canceled)]
    [InlineData("throw", EditorActionStatus.Failed)]
    [InlineData("reject", EditorActionStatus.InvalidArguments)]
    public void ActionFailuresRetainStatusAndNeutralDiagnostics(
        string value,
        EditorActionStatus expected
    ) {
        EditorActionResult result = m_runtime.interactions.For("tests/global").Execute("tests.result", value);
        Assert.Equal(expected, result.status);
        Assert.False(result.accepted);
        Assert.False(string.IsNullOrWhiteSpace(result.message));
        Assert.Equal(result.message, result.diagnostic!.message);
        Assert.Equal("tests.result", result.diagnostic.semanticID);
    }

    [Fact]
    public void MissingActionsAndInvalidArgumentsHaveDifferentOutcomes()
    {
        EditorInteraction interaction = m_runtime.interactions.For("tests/global");
        Assert.Equal(EditorActionStatus.NotFound, interaction.Execute("tests.unknown").status);
        Assert.Equal(EditorActionStatus.InvalidArguments, interaction.Execute("tests.result", 42).status);
    }

    [Fact]
    public void RetiredTargetsAreRejectedBeforeSelectionChanges()
    {
        var target = new SelectionQueueTarget();
        Assert.True(m_identities.Register(target));
        EditorInteraction interaction = m_runtime.interactions.For("tests/global", target);
        m_identities.Unregister(target);
        EditorActionResult result = interaction.Execute("editor/select");
        Assert.Equal(EditorActionStatus.TargetUnavailable, result.status);
        Assert.Null(m_runtime.interactions.selection.selectedTarget);
    }

    [Fact]
    public void ActionsCannotExecuteOnACommunicationThread()
    {
        EditorInteraction interaction = m_runtime.interactions.For("tests/global");
        Exception? failure = null;
        var thread = new Thread(() => failure = Record.Exception(() => interaction.Execute("tests.result", "ok")));
        thread.Start();
        thread.Join();
        Assert.IsType<InvalidOperationException>(failure);
        Assert.Contains("owning thread", failure.Message);
    }
}
