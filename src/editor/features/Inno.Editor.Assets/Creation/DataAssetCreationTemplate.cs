using System;
using Inno.Assets;

namespace Inno.Editor.Assets;

internal sealed class DataAssetCreationTemplate(Type type) : AssetCreationTemplate
{
    /// <inheritdoc/>
    public override Type assetType => type;

    /// <inheritdoc/>
    public override AssetObject Create()
        => (AssetObject)(Activator.CreateInstance(type)
                         ?? throw new InvalidOperationException($"Asset type '{type.FullName}' could not be created."));
}
