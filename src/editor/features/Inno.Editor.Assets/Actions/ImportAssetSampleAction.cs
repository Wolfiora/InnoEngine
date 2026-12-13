using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

[EditorAction(
    AssetActionIDs.IMPORT_SAMPLE,
    "panel/asset.file-browser",
    description = "Imports the target asset sample into the project source."
)]
[EditorMenu(AssetActionIDs.IMPORT_SAMPLE, "panel/asset.file-browser", "Import Sample", order: 120)]
internal sealed class ImportAssetSampleAction(
    AssetEditingModule assets,
    AssetSampleImportModule imports
) : EditorAction<AssetFileEntry>
{
    private readonly AssetSample m_assetSample = new();

    /// <inheritdoc/>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry> context)
    {
        if (!context.target.isSample)
        {
            return new EditorActionAvailability("Only asset samples can be imported.");
        }
        if (!imports.canImport)
        {
            return new EditorActionAvailability("Sample import is unavailable in this Editor session.");
        }
        try
        {
            var target = new AssetPath(new AssetSourceID(), m_assetSample.GetImportName(context.target.assetPath));
            return assets.pipeline.TryGetFileSystemEntry(target, out _)
                   ? new EditorActionAvailability("A project asset already uses the sample's import name.")
                   : new EditorActionAvailability();
        }
        catch (ArgumentException)
        {
            return new EditorActionAvailability("The sample path cannot produce a project import name.");
        }
    }

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<AssetFileEntry> context)
        => context.target.isSample ? new EditorActionPresentation(true) : new EditorActionPresentation(false);

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        imports.Request(context.target.assetPath);
        return new EditorActionResult();
    }
}
