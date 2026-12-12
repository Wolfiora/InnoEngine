using System;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private Guid m_codeDocumentToOpen;

    internal AvaloniaCodeEditor CreateCodeEditor() => new(m_interactions, m_pending.Enqueue, RefreshCodeShortcuts);

    internal Guid TakeCodeDocumentToOpen()
    {
        Guid document = m_codeDocumentToOpen;
        m_codeDocumentToOpen = Guid.Empty;
        return document;
    }

    private void OpenCodeAsset(EditorObjectReference reference)
        => Execute(new EditorActionRequest(AssetActionIDs.OPEN, [reference]));

    private void OpenCodeDocument(Guid document)
    {
        if (m_interactions.For("editor/global").Execute("editor/open-panel", CodeEditorPanel.ID).succeeded)
        {
            m_codeDocumentToOpen = document;
        }
    }

    private void RefreshCodeShortcuts() => m_menuNeedsRefresh = true;
}
