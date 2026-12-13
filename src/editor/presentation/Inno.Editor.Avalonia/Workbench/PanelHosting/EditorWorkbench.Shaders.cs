using System;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private readonly EditorTextDocuments m_editorTextDocuments = new();
    private Guid m_shaderDocumentToOpen;

    internal AvaloniaShaderGraphPanel CreateShaderGraph()
        => new(
            m_interactions,
            m_pending.Enqueue,
            m_inspector.PublishShaderSelection,
            m_inspector.GetShaderCheckUnavailableReason,
            m_inspector.RequestShaderCheck,
            OpenCodeAsset,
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
            || value is null || value.identity.persistentID != reference.persistentID
        ) {
            return;
        }
        AssetPath path = value switch
        {
            AssetObject asset => asset.assetPath,
            AssetFileEntry file => file.assetPath,
            _ => default
        };
        if (!path.isValid)
        {
            return;
        }
        EditorDocumentContext? document = m_interactions.documents.documents.FirstOrDefault(
            candidate => candidate.assetPath == path.ToString() && m_editorTextDocuments.Find(m_interactions, candidate) is not null
        );
        if (document is not null)
        {
            OpenCodeDocument(document.documentID);
            return;
        }
        if (document is null && m_interactions.TryGetModule(out ShaderDocuments? documents)
            && value is AssetFileEntry entry && documents is not null && documents.TryGet(entry, out ShaderDocument source)
        ) {
            document = m_interactions.documents.documents.FirstOrDefault(candidate => candidate.documentID == source.documentID);
        }
        if (document is null)
        {
            return;
        }
        if (!m_interactions.For("editor/global").Execute("editor/open-panel", ShaderGraphPanel.ID).succeeded)
        {
            return;
        }
        m_shaderDocumentToOpen = document.documentID;
    }
}
