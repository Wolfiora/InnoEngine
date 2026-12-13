using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

internal sealed class AssetReferenceFormatter
{
    internal string Format(AssetInfo info) => Format(info.persistentID, info.stableAssetTypeID);

    internal string Format(
        Guid id,
        Guid type
    ) => $"asset/{id:D}/{type:D}";
}
