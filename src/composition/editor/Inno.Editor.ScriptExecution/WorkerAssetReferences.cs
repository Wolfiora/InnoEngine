using System;
using Inno.Assets;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Runtime;

namespace Inno.Editor.ScriptExecution;

internal sealed class WorkerAssetReferences(
    RuntimeSession owner,
    TypeCatalog types
) : IEditorValueReferences
{
    /// <inheritdoc/>
    public object Read(
        Type type,
        string token
    ) {
        string[] parts = token.Split('/');
        if (!typeof(AssetObject).IsAssignableFrom(type) || parts.Length != 3 || parts[0] != "asset"
            || !Guid.TryParseExact(parts[1], "D", out Guid id) || id == Guid.Empty
            || !Guid.TryParseExact(parts[2], "D", out Guid stableType) || stableType == Guid.Empty
        ) {
            throw new ArgumentException("A deployed asset identity and stable type are required.", nameof(token));
        }
        IAssetReferenceResolver assets = owner.assets;
        return assets.Resolve(id, stableType, string.Empty, type, "$editor");
    }

    /// <inheritdoc/>
    public string Write(object value)
    {
        if (value is not AssetObject asset || asset.isMissing)
        {
            throw new InvalidOperationException("The property does not reference an available Play asset.");
        }
        Guid id = asset.identity.persistentID;
        if (asset.identity.runtimeIdentity is null && string.IsNullOrEmpty(asset.assetPath.localPath))
        {
            transientCount++;
            return $"runtime-asset/{id:D}";
        }

        // Observing a leased asset must not load or pin it in the runtime database.
        if (!ReferenceEquals(owner.identities.Get<AssetObject>(id), asset))
        {
            throw new InvalidOperationException("The asset does not belong to the current Play session.");
        }
        return $"asset/{id:D}/{types.GetTypeRef(asset.GetType()).stableID:D}";
    }

    internal int transientCount { get; private set; }
}
