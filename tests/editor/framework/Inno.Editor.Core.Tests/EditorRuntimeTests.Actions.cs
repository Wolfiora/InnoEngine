using System;
using System.Threading;
using Xunit;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

public sealed partial class EditorRuntimeTests
{
    [Fact]
    public void EqualContributionsAreRejectedWithBothSources()
    {
        EditorInteraction interaction = m_runtime.interactions.For("tests/global", 42);
        Assert.False(interaction.Query("tests.conflict").isEnabled);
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
        Assert.False(interaction.Query("tests.result", "ok").isVisible);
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
