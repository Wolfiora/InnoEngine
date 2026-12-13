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
            return EditorActionAvailability.Unavailable("Only asset samples can be imported.");
        }
        if (!imports.canImport)
        {
            return EditorActionAvailability.Unavailable("Sample import is unavailable in this Editor session.");
        }
        try
        {
            AssetPath target = AssetPath.Project(m_assetSample.GetImportName(context.target.assetPath));
            return assets.pipeline.TryGetFileSystemEntry(target, out _)
                   ? EditorActionAvailability.Unavailable("A project asset already uses the sample's import name.")
                   : EditorActionAvailability.available;
        }
        catch (ArgumentException)
        {
            return EditorActionAvailability.Unavailable("The sample path cannot produce a project import name.");
        }
    }

    /// <inheritdoc/>
    protected override EditorActionPresentation Describe(EditorActionContext<AssetFileEntry> context)
        => context.target.isSample ? EditorActionPresentation.visible : EditorActionPresentation.hidden;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        imports.Request(context.target.assetPath);
        return EditorActionResult.Success();
    }
}
