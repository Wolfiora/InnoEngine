using System;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.FileBrowser;

[EditorAction(
    FileBrowserInteractionIDs.C_IMPORT_SAMPLE,
    FileBrowserInteractionIDs.C_AREA,
    description = "Imports the target asset sample into the project source."
)]
[EditorMenu(FileBrowserInteractionIDs.C_IMPORT_SAMPLE, FileBrowserInteractionIDs.C_AREA, "Import Sample", order: 120)]
internal sealed class ImportAssetSampleCommand(
    AssetBrowserModule assets,
    AssetSampleImportModule imports
) : EditorAction<AssetFileEntry>
{
    /// <summary>
    /// Determines whether the selected asset sample can be imported into the Project source.
    /// </summary>
    /// <param name="context">
    /// The action context containing the selected indexed asset entry.
    /// </param>
    /// <returns>
    /// The visibility and availability state for importing the selected sample.
    /// </returns>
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
            AssetPath target = AssetPath.Project(AssetSample.GetImportName(context.target.assetPath));
            return assets.edits.pipeline.TryGetFileSystemEntry(target, out _)
                   ? EditorActionAvailability.Unavailable("A project asset already uses the sample's import name.")
                   : EditorActionAvailability.available;
        }
        catch (ArgumentException)
        {
            return EditorActionAvailability.Unavailable("The sample path cannot produce a project import name.");
        }
    }

    /// <summary>
    /// Imports the selected sample into the Project source and records the operation in editor history.
    /// </summary>
    /// <param name="context">
    /// The action context containing the selected sample and history transaction.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionPresentation Describe(EditorActionContext<AssetFileEntry> context)
        => context.target.isSample ? EditorActionPresentation.visible : EditorActionPresentation.hidden;

    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        imports.Request(context.target.assetPath);
        return EditorActionResult.Success();
    }
}
