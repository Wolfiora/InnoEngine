using System;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Graphs;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Interactions;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

[EditorAction(
    "shader/reveal-source",
    ShaderEditorCanvas.C_AREA,
    description = "Reveals the source of the selected shader function node."
)]
internal sealed class RevealShaderFunction(
    ShaderEditorWorkspace documents,
    AssetBrowserModule browser
) : ShaderSelectionAction(documents)
{
    /// <summary>
    /// Gets whether writes is active for the current instance.
    /// </summary>
    protected override bool writes => false;

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry> context)
    {
        EditorActionAvailability selection = base.Query(context);
        if (!selection.canExecute)
        {
            return selection;
        }
        ShaderEditorWorkspace.Draft draft = documents.Open(context.target);
        GraphDocument graph = documents.documents.Read(draft.source).document;
        string? definition = draft.canvas.selectedNodes.Count == 1
                             ? graph.FindNode(draft.canvas.selectedNodes.First())?.definitionID
                             : null;
        return definition is "inno.shader.source" or ShaderGraphNodes.C_CALL_DEFINITION_ID
               ? EditorActionAvailability.available
               : EditorActionAvailability.Unavailable("Select exactly one Shader source or function call node.");
    }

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
        GraphNodeRecord node = documents.documents.Read(draft.source).document.FindNode(draft.canvas.selectedNodes.First())!;
        Reveal(documents, browser, ShaderGraphDocument.Read(node, "sourceId", Guid.Empty, documents.serialization, documents.context));
        return EditorActionResult.Success();
    }

    internal static void Reveal(
        ShaderEditorWorkspace documents,
        AssetBrowserModule browser,
        Guid sourceID
    ) {
        if (!documents.assets.TryGetInfo(sourceID, out AssetInfo? info) || info is null)
        {
            throw new IOException("Referenced Shader authoring asset is missing. Select a replacement in the node.");
        }
        if (!documents.assets.TryGetFileSystemEntry(info.assetPath, out AssetFileEntry entry))
        {
            throw new FileNotFoundException(
                "Referenced Shader authoring asset is missing from the Asset Browser.",
                info.assetPath.ToString()
            );
        }
        string parent = Path.GetDirectoryName(info.assetPath.localPath)?.Replace('\\', '/') ?? string.Empty;
        browser.browser.SetCurrentDirectory(new AssetPath(info.assetPath.source, parent).ToString());
        _ = documents.interactions.For("editor/global", entry).Select();
        documents.interactions.For("editor/global").Execute("editor/open-panel", "asset.file-browser");
    }
}
