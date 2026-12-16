using System;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.state")]
public sealed class TestModule : EditorModule
{
    public static int startCount;
    public static int stopCount;
    public static int stateValue;
    public static int restoredStateValue;
    public static int configurationAtStart;
    public static bool rebuildDuringRestore;
    public static bool captureFailure;
    public static bool throwOnStart;
    public static bool throwOnStop;
    public static int pendingStops;

    private TypeCatalog? m_types;

    [SerializableProperty(PropertyVisibility.Hide)]
    public int configuration { get; set; }

    internal static bool rebuildDuringStart { get; set; }

    protected override void Capture(EditorState state)
    {
        if (captureFailure)
        {
            throw new InvalidOperationException("The test module state cannot be captured.");
        }
        state.Set("value", stateValue);
    }

    protected override void Restore(EditorState state)
    {
        restoredStateValue = state.Get("value", 0);
        if (!rebuildDuringRestore)
        {
            return;
        }
        rebuildDuringRestore = false;
        m_types!.Rebuild();
    }

    protected override void OnStart(EditorContext context)
    {
        m_types = context.services.Get<TypeCatalog>();
        configurationAtStart = configuration;
        startCount++;
        if (throwOnStart)
        {
            throw new InvalidOperationException("Injected module startup failure.");
        }
        if (rebuildDuringStart)
        {
            rebuildDuringStart = false;
            m_types.Rebuild();
        }
    }

    protected override void OnStop(EditorContext context)
    {
        stopCount++;
        ShutdownOrder.events.Add("module.stop");
        if (pendingStops-- > 0)
        {
            throw new RetirementPendingException("Module-owned work has not drained.");
        }
        if (throwOnStop)
        {
            throw new InvalidOperationException("Injected module stop failure.");
        }
    }
}
