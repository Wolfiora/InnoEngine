using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.UI;
using Inno.UI.Assets;

namespace Inno.Editor.UI;

[EditorModule(MODULE_ID, order = 170)]
internal sealed class UIDocumentDrafts : AssetTextDocuments
{
    internal const string MODULE_ID = "ui.documents";
    internal const string PROVIDER_ID = "inno.ui.document";
    internal const string HISTORY = "inno.ui.document/draft";
    internal const string EDIT = "ui/edit-document-text";

    private AssetPipeline m_assets = null!;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_assets = context.services.Get<AssetPipeline>();
        StartDocuments(context, PROVIDER_ID, HISTORY, [".iuidocument", ".rml"], "UI Document", EDIT);
    }

    /// <inheritdoc/>
    protected override string ReadLanguage(AssetPath path)
        => TryReadSelection(m_assets, path, out UIDocumentLanguageID language, out _) ? language.value : string.Empty;

    internal static bool TryReadSelection(
        AssetPipeline assets,
        AssetPath path,
        out UIDocumentLanguageID language,
        out string implementationID
    ) {
        if (path.localPath.EndsWith(".iuidocument", StringComparison.OrdinalIgnoreCase)
            && assets.GetImportSettings(path).value is UIDocumentImportSettings settings
            && !string.IsNullOrWhiteSpace(settings.languageId)
            && !string.IsNullOrWhiteSpace(settings.implementationId)
        ) {
            language = new UIDocumentLanguageID(settings.languageId);
            implementationID = settings.implementationId;
            return true;
        }
        if (path.localPath.EndsWith(".rml", StringComparison.OrdinalIgnoreCase)
            && assets.TryLoad(path, out UIDocumentAsset? asset)
            && asset?.source is UIDocumentSource source
        ) {
            language = source.language;
            implementationID = asset.implementationID;
            return true;
        }
        language = default;
        implementationID = string.Empty;
        return false;
    }
}
