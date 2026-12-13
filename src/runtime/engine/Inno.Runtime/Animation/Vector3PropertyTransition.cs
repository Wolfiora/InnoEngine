using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("8a96b2c3-12d2-4253-925d-a4888e84be07")]
internal sealed class Vector3PropertyTransition : AnimationPropertyTransition<Vector3>
{
    /// <inheritdoc/>
    public override string label => "Curve";

    /// <inheritdoc/>
    protected override Vector3 EvaluateValue(
        Vector3 left,
        Vector3 right,
        float progress
    ) => Vector3.Lerp(left, right, progress);
}
