using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("a52acbff-613b-4ff1-85df-62dd34831f48")]
internal sealed class FloatPropertyTransition : AnimationPropertyTransition<float>
{
    private readonly MathHelper m_scalars = new();

    /// <inheritdoc/>
    public override string label => "Curve";

    /// <inheritdoc/>
    protected override float EvaluateValue(
        float left,
        float right,
        float progress
    ) => m_scalars.Lerp(left, right, progress);
}
