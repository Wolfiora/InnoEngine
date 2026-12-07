using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private AvaloniaShaderGraphPanel? m_shaderGraph;

    private void OpenShaderGraph(EditorObjectReference reference)
    {
        if (!m_interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? value)
            || value is not AssetFileEntry entry || entry.identity.persistentID != reference.persistentID
            || !m_interactions.TryGetModule(out ShaderDocuments? documents) || documents is null
            || !documents.TryGet(entry, out ShaderDocument source)
        ) {
            return;
        }
        if (!m_interactions.For("editor/global").Execute("editor/open-panel", AvaloniaStandardPanel.C_SHADER).succeeded)
        {
            return;
        }
        ShowShaderGraph().Open(source.documentID);
    }

    private AvaloniaShaderGraphPanel ShowShaderGraph()
        => m_shaderGraph ??= new AvaloniaShaderGraphPanel(m_interactions, m_presentation, m_pending.Enqueue);

    private void CloseShaderGraph()
    {
        AvaloniaShaderGraphPanel? graph = m_shaderGraph;
        m_shaderGraph = null;
        graph?.Retire();
    }

    private void AdvanceShaderGraphs() => m_shaderGraph?.Advance();
}
