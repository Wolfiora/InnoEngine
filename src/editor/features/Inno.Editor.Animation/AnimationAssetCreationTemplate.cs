using Inno.Animation;
using Inno.Editor.Assets;

namespace Inno.Editor.Animation;

[AssetCreationMenu("inno.asset-create.animation", "Animation", AnimationAsset.SOURCE_EXTENSION, "New Animation", groupOrder: 300)]
internal sealed class AnimationAssetCreationTemplate : AssetCreationTemplate<AnimationAsset>
{
    /// <inheritdoc/>
    protected override AnimationAsset CreateAsset() => new() { motions = [new AnimationMotion { name = "Default" }] };
}
