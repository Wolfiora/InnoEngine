using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.stop-observer", order = 900)]
public sealed class AStopObserverModule : EditorModule
{
    private IEditorInteractionHost? m_interactions;

    public TestModule? startedDependency { get; private set; }
    public bool foundDependencyDuringStop { get; private set; }
    public bool foundSelfDuringStart { get; private set; }
    public bool foundSelfDuringStop { get; private set; }

    protected override void OnStart(EditorContext context)
    {
        m_interactions = context.services.Get<IEditorInteractionHost>();
        startedDependency = context.modules.Get<TestModule>();
        foundSelfDuringStart = context.modules.TryGet<AStopObserverModule>(out _);
    }

    protected override void OnStop(EditorContext context)
    {
        EditorRuntimeProbe probe = context.services.Get<EditorRuntimeProbe>();
        probe.observerStops++;
        foundDependencyDuringStop = ReferenceEquals(context.modules.Get<TestModule>(), startedDependency);
        foundSelfDuringStop = ReferenceEquals(context.modules.Get<AStopObserverModule>(), this);
        if (m_interactions!.history.isFaulted)
        {
            return;
        }
        using EditorHistoryTransaction transaction = m_interactions.history.BeginTransaction("Shutdown probe");
        probe.historyAvailableDuringStop = transaction.Rollback().succeeded;
    }
}
