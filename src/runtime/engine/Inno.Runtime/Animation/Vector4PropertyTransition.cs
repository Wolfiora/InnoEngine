using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("48a7bf46-5552-41fc-9be2-866a42034c47")]
internal sealed class Vector4PropertyTransition : AnimationPropertyTransition<Vector4>
{
    /// <inheritdoc/>
    public override string label => "Curve";

    /// <inheritdoc/>
    protected override Vector4 EvaluateValue(
        Vector4 left,
        Vector4 right,
        float progress
    ) => Vector4.Lerp(left, right, progress);
}
