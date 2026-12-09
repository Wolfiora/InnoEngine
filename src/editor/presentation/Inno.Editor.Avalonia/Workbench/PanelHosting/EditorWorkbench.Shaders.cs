using System;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private Guid m_shaderDocumentToOpen;

    internal AvaloniaShaderGraphPanel CreateShaderGraph()
        => new(
            m_interactions,
            m_pending.Enqueue,
            m_inspector.PublishShaderSelection,
            m_inspector.GetShaderCheckUnavailableReason,
            m_inspector.RequestShaderCheck,
            () => m_menuNeedsRefresh = true
        );

    internal Guid TakeShaderDocumentToOpen()
    {
        Guid document = m_shaderDocumentToOpen;
        m_shaderDocumentToOpen = Guid.Empty;
        return document;
    }

    private void OpenShaderGraph(EditorObjectReference reference)
    {
        if (!m_interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? value)
            || value is not AssetFileEntry entry || entry.identity.persistentID != reference.persistentID
            || !m_interactions.TryGetModule(out ShaderDocuments? documents) || documents is null
            || !documents.TryGet(entry, out ShaderDocument source)
        ) {
            return;
        }
        if (!m_interactions.For("editor/global").Execute("editor/open-panel", ShaderGraphPanel.ID).succeeded)
        {
            return;
        }
        m_shaderDocumentToOpen = source.documentID;
    }
}
