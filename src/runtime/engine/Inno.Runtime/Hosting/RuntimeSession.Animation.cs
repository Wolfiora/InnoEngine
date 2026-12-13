using System;
using Inno.Animation;
using Inno.Core.Logging;
using Inno.Scene;

namespace Inno.Runtime;

public sealed partial class RuntimeSession
{
    internal void ApplyAnimationProperty(
        GameObject owner,
        AnimationPropertyBinding binding,
        AnimationExtensionSegment segment
    ) => m_animationProperties.Apply(owner, binding, m_host.types, m_host.serialization, m_snapshotAssets, segment);

    internal void ReportAnimationPropertyFailure(
        string binding,
        Exception error
    ) => m_animationPropertyLog.Write(LogLevel.Warn, $"Animation property '{binding}' could not be applied: {error.Message}");
}
