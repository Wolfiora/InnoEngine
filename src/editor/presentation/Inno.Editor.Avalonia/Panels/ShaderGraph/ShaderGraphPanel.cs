using System;
using Avalonia.Controls;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

[EditorPanel(ShaderGraphPanel.C_ID, "Shader Editor", order: 230, defaultOpen: false, menuPath: "Authoring")]
internal sealed class ShaderGraphPanel(Func<EditorWorkbench> workbench) : AvaloniaViewPanel<AvaloniaShaderGraphPanel>
{
    internal const string C_ID = "rendering.shader-editor";

    private Guid m_activeAssetID;

    internal override AvaloniaDockRegion defaultRegion => AvaloniaDockRegion.Center;

    internal override string panelGlyph => EditorIcons.C_SHADER;

    /// <summary>
    /// Records the persistent identity of the active Shader source for the current project.
    /// </summary>
    /// <param name="state">
    /// Receives the project-local panel state.
    /// </param>
    protected override void Capture(EditorState state) => state.Set("activeShader", m_activeAssetID);

    /// <summary>
    /// Restores the last active Shader source identity before the panel is shown.
    /// </summary>
    /// <param name="state">
    /// Supplies the project-local panel state.
    /// </param>
    protected override void Restore(EditorState state) => m_activeAssetID = state.Get("activeShader", Guid.Empty);

    /// <inheritdoc/>
    protected override AvaloniaShaderGraphPanel CreateView(EditorContext context) => workbench().CreateShaderGraph();

    internal override void DrawControl(Control view)
    {
        AvaloniaShaderGraphPanel graph = (AvaloniaShaderGraphPanel)view;
        Guid document = workbench().TakeShaderDocumentToOpen();
        if (document != Guid.Empty)
        {
            graph.Open(document);
        }
        graph.Advance(m_activeAssetID);
        if (graph.activeAssetID != Guid.Empty)
        {
            m_activeAssetID = graph.activeAssetID;
        }
    }
}
