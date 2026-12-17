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
    private EditorRuntimeProbe m_probe = null!;
    private TypeCatalog? m_types;

    [SerializableProperty(PropertyVisibility.Hide)]
    public int configuration { get; set; }

    protected override void Capture(EditorState state)
    {
        if (m_probe.captureFailure)
        {
            throw new InvalidOperationException("The test module state cannot be captured.");
        }
        state.Set("value", m_probe.stateValue);
    }

    protected override void Restore(EditorState state)
    {
        m_probe.restoredStateValue = state.Get("value", 0);
        if (!m_probe.rebuildDuringRestore)
        {
            return;
        }
        m_probe.rebuildDuringRestore = false;
        m_types!.Rebuild();
    }

    protected override void OnStart(EditorContext context)
    {
        m_probe = context.services.Get<EditorRuntimeProbe>();
        m_types = context.services.Get<TypeCatalog>();
        m_probe.configurationAtStart = configuration;
        m_probe.startCount++;
        if (m_probe.throwOnStart)
        {
            throw new InvalidOperationException("Injected module startup failure.");
        }
        if (m_probe.rebuildDuringStart)
        {
            m_probe.rebuildDuringStart = false;
            m_types.Rebuild();
        }
    }

    protected override void OnStop(EditorContext context)
    {
        m_probe.stopCount++;
        m_probe.events.Add("module.stop");
        if (m_probe.pendingStops-- > 0)
        {
            throw new RetirementPendingException("Module-owned work has not drained.");
        }
        if (m_probe.throwOnStop)
        {
            throw new InvalidOperationException("Injected module stop failure.");
        }
    }
}
