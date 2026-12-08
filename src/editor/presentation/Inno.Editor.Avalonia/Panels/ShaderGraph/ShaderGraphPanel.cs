using System;
using Inno.Editor.Core;

namespace Inno.Editor.Avalonia;

[EditorPanel(ShaderGraphPanel.C_ID, "Shader Editor", order: 230, defaultOpen: false, menuPath: "Authoring")]
internal sealed class ShaderGraphPanel : EditorPanel
{
    internal const string C_ID = "rendering.shader-editor";

    private Guid m_activeAssetID;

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
    protected override void OnDraw(EditorContext context) {}

    internal void Advance(AvaloniaShaderGraphPanel view)
    {
        view.Advance(m_activeAssetID);
        if (view.activeAssetID != Guid.Empty)
        {
            m_activeAssetID = view.activeAssetID;
        }
    }
}
