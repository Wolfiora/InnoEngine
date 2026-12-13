using System;
using System.Collections.Generic;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Extensibility.Types;
using Inno.Text;

namespace Inno.Editor.Icons;

/// <summary>
/// Resolves explicitly registered glyphs against committed authoring font artifacts.
/// </summary>
public sealed class EditorFontIcons
{
    /// <summary>
    /// The imported artifact containing the encoded font.
    /// </summary>
    public const string FONT_DATA_OUTPUT = "font-data";

    /// <summary>
    /// Reads registered glyphs that have a usable authoring font artifact.
    /// </summary>
    /// <param name="icons">
    /// The current Editor icon registrations.
    /// </param>
    /// <param name="pipeline">
    /// The live asset catalog and artifact owner.
    /// </param>
    /// <param name="types">
    /// The active type catalog used to identify imported fonts.
    /// </param>
    /// <returns>
    /// Icon IDs, persistent font identities, immutable font bundle keys and Unicode text.
    /// </returns>
    public IReadOnlyList<(string id, Guid fontID, AssetArtifactKey fontKey, string text)> Read(
        EditorTypeIconCatalog icons,
        AssetPipeline pipeline,
        TypeCacheSnapshot types
    ) {
        var assetScopeRules = new AssetScopeRules();
        Guid fontTypeID = types.GetTypeRef(typeof(FontAsset)).stableID;
        ScopedAssetLookup visible = pipeline.ForScope(AssetDeploymentScope.AuthoringOnly);
        List<(string id, Guid fontID, AssetArtifactKey fontKey, string text)> result = [];
        foreach ((string id, Guid fontID, string text) in icons.ReadGlyphs())
        {
            if (pipeline.TryGetInfo(fontID, out AssetInfo? info)
                && info is { status: AssetImportStatus.Imported }
                && info.stableAssetTypeID == fontTypeID
                && assetScopeRules.ReadPathScope(info.assetPath) == AssetDeploymentScope.AuthoringOnly
                && visible.CanAccess(info.assetPath)
                && pipeline.TryGetArtifact(fontID, FONT_DATA_OUTPUT, out AssetArtifactInfo? artifact)
                && artifact is not null
            ) {
                result.Add((id, fontID, artifact.key, text));
            }
        }
        return result;
    }
}
