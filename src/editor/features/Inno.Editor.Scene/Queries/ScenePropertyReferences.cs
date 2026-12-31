using System;
using System.Globalization;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Scene;

namespace Inno.Editor.Scene;

internal sealed class ScenePropertyReferences(
    GameScene? scene,
    EditorSceneWorkspace workspace,
    IEditorInteractionHost interactions
) : IEditorValueReferences
{
    /// <inheritdoc/>
    public object Read(
        Type type,
        string token
    ) {
        string[] parts = token.Split('/');
        if (typeof(AssetObject).IsAssignableFrom(type) && parts.Length == 3 && parts[0] == "asset")
        {
            IAssetReferenceResolver assets = workspace.pipeline.ForScope(AssetDeploymentScope.Runtime);
            return assets.Resolve(Guid.Parse(parts[1]), Guid.Parse(parts[2]), string.Empty, type, "$editor");
        }
        if (!typeof(EngineObject).IsAssignableFrom(type) || parts.Length != 4 || parts[0] != "scene"
            || scene?.identity.runtimeIdentity is not RuntimeIdentity owner
            || int.Parse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture) != owner.domainID.value
        ) {
            throw new ArgumentException("The reference does not belong to this scene property owner.", nameof(token));
        }
        var address = new RuntimeIdentity(owner.domainID, int.Parse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture));
        if (!interactions.TryResolveIdentity(address, out IdentityObject? resolved)
            || resolved is not EngineObject target || target.isDestroyed || target.identity.persistentID != Guid.Parse(parts[3])
            || !type.IsInstanceOfType(target) || !BelongsToScene(target)
        ) {
            throw new ArgumentException("The exact scene reference is unavailable or incompatible.", nameof(token));
        }
        return target;
    }

    /// <inheritdoc/>
    public string Write(object value)
    {
        if (value is AssetObject asset)
        {
            Guid type = workspace.types.GetTypeRef(asset.GetType()).stableID;
            string token = FormatAsset(asset.identity.persistentID, type);
            AssetObject canonical = (AssetObject)Read(asset.GetType(), token);
            if (!ReferenceEquals(canonical, asset))
            {
                throw new InvalidOperationException("The property references a different asset generation.");
            }
            return token;
        }
        if (value is not EngineObject target || target.isDestroyed || !BelongsToScene(target)
            || target.identity.runtimeIdentity is not RuntimeIdentity address
            || !interactions.TryResolveIdentity(address, out IdentityObject? canonicalTarget) || !ReferenceEquals(canonicalTarget, target)
        ) {
            throw new InvalidOperationException("The property reference is not owned by the current scene.");
        }
        return string.Create(
            CultureInfo.InvariantCulture,
            $"scene/{address.domainID.value}/{address.runtimeID}/{target.identity.persistentID:D}"
        );
    }

    internal static string FormatAsset(
        Guid persistentID,
        Guid typeID
    ) => $"asset/{persistentID:D}/{typeID:D}";

    private bool BelongsToScene(EngineObject target)
        => scene is not null && target switch
    {
        GameScene value => ReferenceEquals(value, scene),
        GameObject value => ReferenceEquals(value.scene, scene),
        GameBehavior component => ReferenceEquals(component.gameObject.scene, scene),
        GameSystem system => scene.GetSystems().Contains(system),
        _ => false
    };
}
