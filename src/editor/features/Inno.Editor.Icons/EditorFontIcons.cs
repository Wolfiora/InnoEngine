using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;
using Inno.Text;
using Inno.Text.Assets;

namespace Inno.Editor.Icons;

/// <summary>
/// Reads Editor icon definitions from the current authoring font artifacts.
/// </summary>
public static class EditorFontIcons
{
    /// <summary>
    /// Checks whether an ID is a namespaced font icon outside the built-in namespace.
    /// </summary>
    /// <param name="id">
    /// The font's configured glyph ID.
    /// </param>
    /// <returns>
    /// True when the namespace and name are nonempty and the ID is available for font use.
    /// </returns>
    public static bool IsValidID(string id)
    {
        int separator = id.IndexOf(':');
        return separator > 0 && separator < id.Length - 1
               && separator == id.LastIndexOf(':')
               && !id.StartsWith("inno:", StringComparison.Ordinal)
               && !id.Any(char.IsWhiteSpace);
    }

    /// <summary>
    /// Reads the unique, namespaced glyph definitions from visible and successfully imported fonts.
    /// </summary>
    /// <param name="pipeline">
    /// The live authoring asset catalog and artifact owner.
    /// </param>
    /// <param name="types">
    /// The current type catalog used to identify imported fonts.
    /// </param>
    /// <param name="serialization">
    /// The current serializer for the font importer's named glyph artifact.
    /// </param>
    /// <param name="log">
    /// The diagnostics destination for unusable definitions.
    /// </param>
    /// <returns>
    /// Icon IDs, persistent font identities, immutable font bundle keys and Unicode text.
    /// </returns>
    public static IReadOnlyList<(string id, Guid fontID, AssetArtifactKey fontKey, string text)> Read(
        AssetPipeline pipeline,
        TypeCacheSnapshot types,
        SerializationRegistry serialization,
        Logger log
    ) {
        Guid fontTypeID = types.GetTypeRef(typeof(FontAsset)).stableID;
        ScopedAssetLookup visible = pipeline.ForScope(AssetDeploymentScope.AuthoringOnly);
        List<(string id, Guid fontID, AssetArtifactKey fontKey, string text)> declarations = [];
        foreach (AssetFileEntry entry in pipeline.GetFileSystemEntries(includeDirectories: false))
        {
            if (AssetScopeRules.ReadPathScope(entry.assetPath) != AssetDeploymentScope.AuthoringOnly
                || !pipeline.TryGetInfo(entry.assetPath, out AssetInfo? info)
                || info is null || info.status != AssetImportStatus.Imported || info.stableAssetTypeID != fontTypeID
                || !visible.CanAccess(entry.assetPath)
                || !pipeline.TryGetArtifact(info.persistentID, FontImporter.NAMED_GLYPHS_OUTPUT, out _)
            ) {
                continue;
            }
            try
            {
                using ArtifactLease artifact = pipeline.AcquireArtifact(info.persistentID, FontImporter.NAMED_GLYPHS_OUTPUT);
                FontImportSettings settings = serialization.Deserialize<FontImportSettings>(artifact.ReadAllBytes());
                AssetArtifactKey fontKey = artifact.info.key;
                declarations.AddRange(settings.namedGlyphs.Select(pair => (pair.Key, info.persistentID, fontKey, pair.Value)));
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException)
            {
                log.Write(LogLevel.Warn, $"Could not read named glyphs for font '{entry.assetPath}': {exception.Message}");
            }
        }
        List<(string id, Guid fontID, AssetArtifactKey fontKey, string text)> icons = [];
        foreach (var group in declarations.GroupBy(static glyph => glyph.id, StringComparer.Ordinal))
        {
            (string id, Guid fontID, AssetArtifactKey fontKey, string text) declaration = group.First();
            string id = declaration.id;
            if (!IsValidID(id) || group.Skip(1).Any() || string.IsNullOrWhiteSpace(declaration.text))
            {
                log.Write(LogLevel.Warn, $"Font icon '{id}' has an invalid or duplicate ID or empty text.");
                continue;
            }
            icons.Add(declaration);
        }
        return icons;
    }
}
