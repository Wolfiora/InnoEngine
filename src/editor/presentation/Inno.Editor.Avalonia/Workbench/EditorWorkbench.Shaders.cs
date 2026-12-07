using Avalonia.Controls;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private AvaloniaShaderGraphWindow? m_shaderWindow;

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
        ShowShaderGraph()?.Open(source.documentID);
    }

    private AvaloniaShaderGraphWindow? ShowShaderGraph()
    {
        if (m_shaderWindow is null && TopLevel.GetTopLevel(this) is Window { IsVisible: true } owner)
        {
            var window = new AvaloniaShaderGraphWindow(m_interactions, m_presentation, m_pending.Enqueue);
            window.Closed += (
                _,
                _
            ) =>
            {
                if (m_shaderWindow == window)
                {
                    m_shaderWindow = null;
                    _ = m_interactions.For("editor/global").Execute("editor/close-panel", AvaloniaStandardPanel.C_SHADER);
                }
            };
            m_shaderWindow = window;
            window.Show(owner);
        }
        return m_shaderWindow;
    }

    private void CloseShaderGraph()
    {
        AvaloniaShaderGraphWindow? window = m_shaderWindow;
        m_shaderWindow = null;
        window?.Close();
    }

    private void AdvanceShaderGraphs() => m_shaderWindow?.Advance();
}
