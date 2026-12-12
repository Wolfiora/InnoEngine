using Inno.Core.Mathematics;
using Inno.Extensibility.Types;

namespace Inno.Runtime;

[StableTypeID("3da3afca-81b9-428b-89bd-0606efb5164f")]
internal sealed class QuaternionPropertyTransition : AnimationPropertyTransition<Quaternion>
{
    /// <inheritdoc/>
    public override string label => "Curve";

    /// <inheritdoc/>
    protected override Quaternion EvaluateValue(
        Quaternion left,
        Quaternion right,
        float progress
    ) => Quaternion.Slerp(left, right, progress);
}
