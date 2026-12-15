using System;
using System.Collections.Generic;
using System.Threading;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Editor.Scripting;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.PlayMode.Tests;

public sealed class EditorPlayModeTests
{
    [Fact]
    public void StateSubscriptionsNotifyAllObserversAndReleaseIndependently()
    {
        using EngineHost host = CreateHost();
        using EditorPlayModeController play = CreateController(host, ScriptCompilationTicketState.Compiling);
        int observed = 0;
        using IDisposable failing = play.ListenStateChanges(_ => throw new InvalidOperationException("Rejected observer."));
        using IDisposable healthy = play.ListenStateChanges(_ => observed++);

        AggregateException error = Assert.Throws<AggregateException>(() => play.EnterPlayMode());

        Assert.Single(error.InnerExceptions);
        Assert.Equal(1, observed);
        Assert.Equal(EditorPlayModeState.Compiling, play.state);
        failing.Dispose();
        healthy.Dispose();
        Assert.True(play.ExitPlayMode());
        play.AdvanceTransition();
        Assert.Equal(EditorPlayModeState.Editing, play.state);
        Assert.Equal(1, observed);
    }

    [Fact]
    public void CompiledPlayWithoutAnExecutionWorkerFailsBeforeChangingSceneOrHistory()
    {
        using EngineHost host = CreateHost();
        using EditorPlayModeController play = CreateController(host, ScriptCompilationTicketState.Succeeded);

        Assert.True(play.EnterPlayMode());
        play.AdvanceTransition();
        Assert.Equal(EditorPlayModeState.Preparing, play.state);
        play.AdvanceTransition();

        Assert.Equal(EditorPlayModeState.Failed, play.state);
        Assert.Contains("isolated execution worker", play.lastFailure);
    }

    [Fact]
    public void CompilationFailureDoesNotEnterPlay()
    {
        using EngineHost host = CreateHost();
        using EditorPlayModeController play = CreateController(host, ScriptCompilationTicketState.Failed);

        Assert.True(play.EnterPlayMode());
        play.AdvanceTransition();

        Assert.Equal(EditorPlayModeState.Failed, play.state);
        Assert.Contains("valid script generation", play.lastFailure, StringComparison.OrdinalIgnoreCase);
    }

    private static EngineHost CreateHost()
        => new EngineHostBuilder().UseMetadataSources(
            new DotNetAssemblyCatalogSource(typeof(EditorPlayModeTests).Assembly),
            new ReflectionTypeCatalogSource(),
            new ReflectionSerializationMetadataSource()
        ).Build();

    private static EditorPlayModeController CreateController(
        EngineHost host,
        ScriptCompilationTicketState state
    ) => new(host, new UnusedScenes(), new Compilation(state), new UnusedHistory(), host.logs);

    private sealed class Compilation(ScriptCompilationTicketState completion) : IEditorScriptCompilation
    {
        public bool requiresExclusiveProgress => false;
        public EditorScriptCompilationProgress progress => new(0, 0f, "Test script status.", false);
        public IScriptCompilationTicket? currentTicket { get; private set; }
        public EditorScriptCompilationState state => EditorScriptCompilationState.Compiling;
        public ScriptCompilationResult? lastCompilation => null;

        public void CancelCompilation(long operationID) {}

        public IScriptCompilationTicket RequestCompilation() => currentTicket = new Ticket(completion);

        private sealed class Ticket(ScriptCompilationTicketState state) : IScriptCompilationTicket
        {
            public long requestID => 1;
            public ScriptCompilationTicketState state { get; } = state;
            public string status => "Test compilation ticket.";
            public ScriptCompilationResult? result => null;
            public bool isCompleted => state != ScriptCompilationTicketState.Compiling;
        }
    }

    private sealed class UnusedScenes : IEditorScenePlayMode
    {
        public (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) CaptureStartSceneSet(
            int maximumScenes,
            int maximumBytes,
            CancellationToken cancellationToken
        ) => throw new NotSupportedException();

        public IDisposable BeginPlayMode(ScriptExecutionSession execution) => throw new NotSupportedException();
    }

    private sealed class UnusedHistory : IEditorHistoryIsolation
    {
        public IDisposable BeginHistoryIsolation() => throw new NotSupportedException();
    }
}
