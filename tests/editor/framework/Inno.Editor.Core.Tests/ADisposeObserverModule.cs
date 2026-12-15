using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.dispose-observer", order = 900)]
public sealed class ADisposeObserverModule : EditorModule
{
    public static bool historyAvailableDuringStop;
    public static bool historyDisposedDuringDispose;
    public static int disposeCount;

    private IEditorInteractionHost? m_interactions;

    public TestModule? startedDependency { get; private set; }
    public bool foundDependencyDuringStop { get; private set; }
    public bool foundSelfDuringStart { get; private set; }
    public bool foundSelfDuringStop { get; private set; }

    protected override void OnStart(EditorContext context)
    {
        m_interactions = context.services.Get<IEditorInteractionHost>();
        startedDependency = context.modules.Get<TestModule>();
        foundSelfDuringStart = context.modules.TryGet<ADisposeObserverModule>(out _);
    }

    protected override void OnStop(EditorContext context)
    {
        foundDependencyDuringStop = ReferenceEquals(context.modules.Get<TestModule>(), startedDependency);
        foundSelfDuringStop = ReferenceEquals(context.modules.Get<ADisposeObserverModule>(), this);
        if (m_interactions!.history.isFaulted)
        {
            return;
        }
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction("Shutdown probe");
        historyAvailableDuringStop = transaction.Rollback().succeeded;
    }

    protected override void OnDispose()
    {
        disposeCount++;
        if (m_interactions is null)
        {
            return;
        }
        try
        {
            using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction("Disposed probe");
        }
        catch (ObjectDisposedException)
        {
            historyDisposedDuringDispose = true;
        }
    }
}
