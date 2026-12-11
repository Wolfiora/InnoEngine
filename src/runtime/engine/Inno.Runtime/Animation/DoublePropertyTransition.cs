using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("ffe58bd3-be79-497a-87b1-1679ae46c07a")]
internal sealed class DoublePropertyTransition : AnimationPropertyTransition<double>
{
    /// <inheritdoc/>
    public override string label => "Curve";

    /// <inheritdoc/>
    protected override double EvaluateValue(
        double left,
        double right,
        float progress
    ) => double.Lerp(left, right, progress);
}
