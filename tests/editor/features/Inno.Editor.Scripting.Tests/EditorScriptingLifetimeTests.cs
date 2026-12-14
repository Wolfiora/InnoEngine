using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using Inno.Assets;
using Inno.Core.Diagnostics;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting.Tests;

public sealed class EditorScriptingLifetimeTests : ScriptingPipelineFixture
{
    [Fact]
    public void ClosingProjectReleasesTheWorkerBeforeProjectDeletion()
    {
        using var fixture = new ScriptingFixture();
        fixture.WriteVersionedBehavior(1);
        fixture.Rescan();
        using EditorInteractionRuntime runtime = fixture.CreateEditorRuntime();
        runtime.Start();
        Assert.True(runtime.interactions.TryGetModule(out IEditorLiveCompilation? scripting));
        Assert.True(runtime.interactions.TryGetModule(out IEditorAuthoring? authoring));
        PumpEditorUntil(
            fixture,
            runtime,
            () => scripting!.state == EditorScriptCompilationState.Ready,
            () => scripting!.progress.status
        );
        using Process process = Process.GetProcessById(Assert.IsType<int>(authoring!.authoring.processID));
        Assert.False(process.HasExited);

        runtime.Dispose();

        Assert.True(process.HasExited);
        fixture.Dispose();
        Assert.False(Directory.Exists(fixture.projectRoot));
    }

    [Fact]
    public void ClosingProjectRevokesSemanticQueriesAndReopeningCreatesFreshState()
    {
        const string SOURCE = "internal sealed class Draft {}";
        m_fixture.Write("Draft.cs", SOURCE);
        m_fixture.Rescan();
        m_fixture.compiler.GenerateProjectFiles();
        var snapshot = new EditorTextSnapshot(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "inno.csharp",
            AssetPath.Project("Draft.cs").ToString(),
            SOURCE,
            false,
            true,
            string.Empty
        );
        IEditorTextSemanticLanguage previous;
        IEditorTextSemanticRevision stale;
        using (EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime())
        {
            runtime.Start();
            Assert.True(runtime.interactions.TryGetModule(out IEditorTextSemanticLanguage? language));
            previous = Assert.IsAssignableFrom<IEditorTextSemanticLanguage>(language);
            stale = Assert.IsAssignableFrom<IEditorTextSemanticRevision>(Complete(previous.OpenAsync(snapshot, default)));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => Complete(stale.AnalyzeAsync(cancellation.Token)));
            Assert.Empty(Complete(stale.AnalyzeAsync(default)).diagnostics);
        }

        using EditorInteractionRuntime reopened = m_fixture.CreateEditorRuntime();
        reopened.Start();
        Assert.True(reopened.interactions.TryGetModule(out IEditorTextSemanticLanguage? current));
        Assert.NotSame(previous, current);
        Assert.Throws<ObjectDisposedException>(() => previous.inputRevision);
        Assert.Throws<InvalidOperationException>(() => Complete(stale.AnalyzeAsync(default)));
        Assert.Throws<InvalidOperationException>(() => Complete(stale.CompleteAsync(0, default)));
        Assert.Throws<InvalidOperationException>(() => Complete(stale.HoverAsync(0, default)));
        IEditorTextSemanticRevision revision = Assert.IsAssignableFrom<IEditorTextSemanticRevision>(
            Complete(current!.OpenAsync(snapshot, default))
        );
        Assert.Empty(Complete(revision.AnalyzeAsync(default)).diagnostics);
    }

    [Fact]
    public void RetiredAuthoringSessionAndCompilerReportsLeaveTheReopenedProject()
    {
        WeakReference retired = CloseProjectWithErrors();
        Assert.DoesNotContain(m_fixture.host.diagnostics.Capture(), report => report.source.displayName == "Script Compiler");
        using EditorInteractionRuntime reopened = m_fixture.CreateEditorRuntime();
        reopened.Start();
        Assert.True(reopened.interactions.TryGetModule(out IEditorLiveCompilation? current));
        PumpEditorUntil(
            m_fixture,
            reopened,
            () => current!.state == EditorScriptCompilationState.Failed,
            () => current!.progress.status
        );
        m_fixture.Write("Draft.cs", "internal sealed class Draft {}");
        m_fixture.Rescan();
        IScriptCompilationTicket repaired = current!.RequestCompilation();
        PumpEditorUntil(m_fixture, reopened, () => repaired.isCompleted, () => repaired.status);
        Assert.True(
            repaired.state == ScriptCompilationTicketState.Succeeded,
            repaired.result is null ? repaired.status : FormatDiagnostics(repaired.result)
        );
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(retired.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference CloseProjectWithErrors()
    {
        m_fixture.Write("Draft.cs", "class Draft { Missing first; Missing second; }");
        m_fixture.Rescan();
        using var other = new DiagnosticHub();
        using IDisposable scope = other.EnterScope();
        using EditorInteractionRuntime runtime = m_fixture.CreateEditorRuntime();
        runtime.Start();
        Assert.True(runtime.interactions.TryGetModule(out IEditorLiveCompilation? scripting));
        Assert.True(runtime.interactions.TryGetModule(out IEditorAuthoring? authoring));
        ScriptAuthoringSession session = authoring!.authoring;
        PumpEditorUntil(
            m_fixture,
            runtime,
            () => scripting!.state == EditorScriptCompilationState.Failed,
            () => scripting!.progress.status
        );
        DiagnosticReport report = Assert.Single(
            m_fixture.host.diagnostics.Capture(),
            entry => entry.source.displayName == "Script Compiler"
        );
        Assert.Equal(2, report.diagnostics.Count(diagnostic => diagnostic.code == "CS0246"));
        Assert.DoesNotContain(other.Capture(), entry => entry.source.displayName == "Script Compiler");
        IScriptCompilationTicket ticket = scripting!.RequestCompilation();
        runtime.Dispose();
        Assert.Equal(ScriptCompilationTicketState.Canceled, ticket.state);
        Assert.Equal(ScriptCompilationTicketState.Failed, scripting.RequestCompilation().state);
        Assert.Throws<ObjectDisposedException>(() => authoring.authoring);
        return new WeakReference(session);
    }

    // Editor runtime and fixture shutdown must stay on their creating thread.
    private T Complete<T>(Task<T> operation) => operation.GetAwaiter().GetResult();
}
