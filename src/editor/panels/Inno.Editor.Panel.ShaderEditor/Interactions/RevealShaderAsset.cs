using System.IO;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Interactions;

namespace Inno.Editor.Panel.ShaderEditor;

[EditorAction(
    "shader/reveal-shader",
    ShaderEditorCanvas.C_AREA,
    description = "Reveals the open shader asset in the File Browser."
)]
internal sealed class RevealShaderAsset(
    ShaderEditorWorkspace documents,
    AssetBrowserModule browser
) : ShaderSelectionAction(documents)
{
    /// <summary>
    /// Gets whether writes is active for the current instance.
    /// </summary>
    protected override bool writes => false;

    /// <summary>
    /// Gets whether needs selection is active for the current instance.
    /// </summary>
    protected override bool needsSelection => false;

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry> context)
    {
        ShaderEditorWorkspace.Draft draft = documents.Open(context.target);
        string parent = Path.GetDirectoryName(draft.source.path.localPath)?.Replace('\\', '/') ?? string.Empty;
        browser.browser.SetCurrentDirectory(new AssetPath(draft.source.path.source, parent).ToString());
        if (!documents.assets.TryGetFileSystemEntry(draft.source.path, out AssetFileEntry entry))
        {
            throw new FileNotFoundException("Shader source is missing from the Asset Browser.", draft.source.path.ToString());
        }
        _ = documents.interactions.For("editor/global", entry).Select();
        documents.interactions.For("editor/global").Execute("editor/open-panel", "asset.file-browser");
        return EditorActionResult.Success();
    }
}
