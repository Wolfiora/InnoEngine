using System;
using System.IO;
using System.Runtime.CompilerServices;
using Xunit;
using Inno.Core.Logging;
using Inno.Editor.Scene;
using Inno.Runtime;

namespace Inno.Editor.Interactions.Tests;

public sealed partial class SceneHistoryTests
{
    [Fact]
    public void WorldRegistrationsRejectDuplicatesAndRetireIndependently()
    {
        SceneQueries queries = GetModule<SceneQueries>(m_runtime);
        using RuntimeSession first = CreatePreview("first");
        using RuntimeSession second = CreatePreview("second");
        using IDisposable firstDomain = m_runtime.interactions.RegisterIdentityDomain(first.identities);
        using IDisposable secondDomain = m_runtime.interactions.RegisterIdentityDomain(second.identities);
        EditorObjectReference firstScene = LoadPreview(first);
        EditorObjectReference secondScene = LoadPreview(second);
        int firstRefreshes = 0;
        int secondRefreshes = 0;
        using IDisposable earlier = queries.Register(first, () => firstRefreshes++);
        using IDisposable later = queries.Register(second, () => secondRefreshes++);
        Assert.Throws<InvalidOperationException>(() => queries.Register(first));
        Assert.Empty(queries.GetObjects(firstScene));
        Assert.Equal(1, firstRefreshes);
        Assert.Equal(0, secondRefreshes);

        earlier.Dispose();
        Assert.Throws<ArgumentException>(() => queries.GetObjects(firstScene));
        Assert.Equal(1, firstRefreshes);
        Assert.Empty(queries.GetObjects(secondScene));
        Assert.Equal(1, secondRefreshes);
        var mismatch = new EditorObjectReference(secondScene.runtimeIdentity, firstScene.persistentID);
        Assert.Throws<ArgumentException>(() => queries.GetObjects(mismatch));

        using IDisposable replacement = queries.Register(first);
        earlier.Dispose();
        Assert.Empty(queries.GetObjects(firstScene));
        later.Dispose();
        Assert.Throws<ArgumentException>(() => queries.GetObjects(secondScene));
    }

    [Fact]
    public void ReopeningProjectRevokesWorldCallbacksAndRejectsStaleQueries()
    {
        SceneQueries oldQueries = GetModule<SceneQueries>(m_runtime);
        IEditorSceneWorkspace oldWorkspace = GetModule<IEditorSceneWorkspace>(m_runtime);
        using RuntimeSession preview = CreatePreview("reopened");
        EditorObjectReference scene = LoadPreview(preview);
        using IDisposable stale = RegisterCallback(oldQueries, preview, out WeakReference callback);
        m_runtime.Dispose();
        Assert.Throws<InvalidOperationException>(() => oldQueries.GetScenes());
        Assert.Throws<InvalidOperationException>(() => oldQueries.Register(preview));
        Assert.Throws<ObjectDisposedException>(() => oldWorkspace.scenes);
        WeakReference retiredWorkspace = OpenAndCloseWorkspace();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(callback.IsAlive);
        Assert.False(retiredWorkspace.IsAlive);

        using EditorInteractionRuntime reopened = OpenProject();
        SceneQueries queries = GetModule<SceneQueries>(reopened);
        using IDisposable domain = reopened.interactions.RegisterIdentityDomain(preview.identities);
        using IDisposable registration = queries.Register(preview);
        stale.Dispose();
        m_reloads.RefreshDiagnostics();
        Assert.Empty(queries.GetObjects(scene));
        using RuntimeSession retired = CreatePreview("retired");
        retired.Dispose();
        Assert.Throws<ObjectDisposedException>(() => queries.Register(retired));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private WeakReference OpenAndCloseWorkspace()
    {
        using EditorInteractionRuntime runtime = OpenProject();
        return new WeakReference(GetModule<IEditorSceneWorkspace>(runtime));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private IDisposable RegisterCallback(
        SceneQueries queries,
        RuntimeSession preview,
        out WeakReference callback
    ) {
        var target = new object();
        callback = new WeakReference(target);
        return queries.Register(preview, () => GC.KeepAlive(target));
    }

    private RuntimeSession CreatePreview(string name)
        => m_host.CreateSession(
            new RuntimeSessionOptions
            {
                kind = RuntimeSessionKind.Preview,
                applicationID = $"inno.tests.{name}",
                createLogSink = _ => new FileLogSink(Path.Combine(m_projectRoot, "Logs", name)),
                jobExecutionMode = RuntimeJobExecutionMode.SingleThread
            }
        );

    private EditorObjectReference LoadPreview(RuntimeSession session)
    {
        using IDisposable scope = session.EnterExecutionScope();
        return EditorObjectReference.Capture(session.scenes.LoadNewSceneAdditive());
    }
}
