using Inno.Assets.Pipeline;
using Inno.Editor.Graph;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

[EditorAction("shader/format", ShaderEditorCanvas.C_AREA)]
internal sealed class FormatShaderGraph(ShaderEditorWorkspace documents) : ShaderSelectionAction(documents)
{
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
        ShaderGraphSnapshot controller = documents.documents.Read(draft.source);
        documents.Apply(
            draft,
            controller,
            ShaderGraphAutoLayout.Apply(controller.document, documents.serialization, documents.context, documents.definitions.Describe),
            "Format Shader Graph"
        );
        draft.frameRequested = true;
        return EditorActionResult.Success();
    }
}
