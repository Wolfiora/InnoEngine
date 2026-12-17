using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Core.Tests;

[EditorModule("tests.update-barrier", order = -200)]
public sealed class UpdateBarrierModule : EditorModule
{
    private EditorRuntimeProbe m_probe = null!;

    public override bool blocksFollowingUpdates
    {
        get
        {
            m_probe.barrierReadCount++;
            if (m_probe.throwWhenRead) throw new InvalidOperationException("Injected module barrier failure.");
            return m_probe.block;
        }
    }

    protected override void OnStart(EditorContext context) => m_probe = context.services.Get<EditorRuntimeProbe>();
}
