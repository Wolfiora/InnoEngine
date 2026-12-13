using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("9f28ad36-e4e2-45ff-917b-32c06f7f72a9")]
internal sealed class Vector2PropertyTransition : AnimationPropertyTransition<Vector2>
{
    /// <inheritdoc/>
    public override string label => "Curve";

    /// <inheritdoc/>
    protected override Vector2 EvaluateValue(
        Vector2 left,
        Vector2 right,
        float progress
    ) => Vector2.Lerp(left, right, progress);
}
