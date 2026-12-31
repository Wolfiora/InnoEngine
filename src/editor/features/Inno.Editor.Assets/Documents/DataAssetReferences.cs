using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

internal sealed class DataAssetReferences(
    AssetPipeline pipeline,
    AssetDeploymentScope scope,
    bool requireAvailable = false
) : IEditorValueReferences
{
    internal DataAssetReferences(
        AssetPipeline pipeline,
        AssetPath owner
    ) : this(pipeline, new AssetScopeRules().ReadReferenceScope(owner)) {}

    /// <inheritdoc/>
    public object Read(
        Type type,
        string token
    ) {
        string[] parts = token.Split('/');
        if (!typeof(AssetObject).IsAssignableFrom(type) || parts.Length != 3 || parts[0] != "asset"
            || !Guid.TryParse(parts[1], out Guid id) || !Guid.TryParse(parts[2], out Guid stableType)
        ) {
            throw new ArgumentException("An asset identity and stable type are required.", nameof(token));
        }
        IAssetReferenceResolver scoped = pipeline.ForScope(scope);
        AssetObject asset = scoped.Resolve(id, stableType, string.Empty, type, "$editor");
        if (requireAvailable
            && (asset.isMissing
                || !pipeline.TryGetInfo(id, out AssetInfo? info)
                || info is not { status: AssetImportStatus.Imported }
                || info.stableAssetTypeID != stableType)
        ) {
            throw new InvalidOperationException("The selected asset is unavailable.");
        }
        return asset;
    }

    /// <inheritdoc/>
    public string Write(object value)
    {
        if (value is not AssetObject asset || asset.identity.persistentID == Guid.Empty
            || !pipeline.TryGetInfo(asset.identity.persistentID, out AssetInfo? info) || info is null
        ) {
            throw new InvalidOperationException("The reference is unavailable in the current asset catalog.");
        }
        return Format(info);
    }

    internal static string Format(AssetInfo info) => Format(info.persistentID, info.stableAssetTypeID);

    internal static string Format(
        Guid id,
        Guid type
    ) => $"asset/{id:D}/{type:D}";
}
