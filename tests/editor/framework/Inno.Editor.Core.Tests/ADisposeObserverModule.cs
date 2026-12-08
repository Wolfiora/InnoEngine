using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.dispose-observer", order: 900)]
public sealed class ADisposeObserverModule(IEditorInteractionHost interactions) : EditorModule
{
    public static bool historyAvailableDuringStop;
    public static bool historyDisposedDuringDispose;
    public static int disposeCount;

    public TestModule? startedDependency { get; private set; }
    public bool foundDependencyDuringStop { get; private set; }
    public bool foundSelfDuringStart { get; private set; }
    public bool foundSelfDuringStop { get; private set; }

    protected override void OnStart(EditorContext context)
    {
        startedDependency = context.modules.Get<TestModule>();
        foundSelfDuringStart = context.modules.TryGet<ADisposeObserverModule>(out _);
    }

    protected override void OnStop(EditorContext context)
    {
        foundDependencyDuringStop = ReferenceEquals(context.modules.Get<TestModule>(), startedDependency);
        foundSelfDuringStop = ReferenceEquals(context.modules.Get<ADisposeObserverModule>(), this);
        if (interactions.history.isFaulted)
        {
            return;
        }
        using EditorHistoryTransaction transaction = interactions.history.BeginTransaction("Shutdown probe");
        historyAvailableDuringStop = transaction.Rollback().succeeded;
    }

    protected override void OnDispose()
    {
        disposeCount++;
        try
        {
            using EditorHistoryTransaction transaction = interactions.history.BeginTransaction("Disposed probe");
        }
        catch (ObjectDisposedException)
        {
            historyDisposedDuringDispose = true;
        }
    }
}
