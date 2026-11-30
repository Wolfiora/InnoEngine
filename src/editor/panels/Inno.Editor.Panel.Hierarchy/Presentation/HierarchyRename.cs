using System;
using Inno.Core.Identity;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;

using EditorUI = Inno.Editor.ImGui.EditorUISession;

namespace Inno.Editor.Panel.Hierarchy;

internal sealed class HierarchyRename(EditorInteractions interactions)
{
    private EditorObjectReference? m_target;
    private string m_buffer = string.Empty;
    private string m_originalName = string.Empty;
    private bool m_requestFocus;

    internal void Begin(EditorObjectReference reference)
    {
        Cancel();
        if (!interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
            || target?.identity.persistentID != reference.persistentID
        ) {
            return;
        }
        string? name = target switch
        {
            GameObject gameObject => gameObject.name,
            GameScene scene => scene.name,
            _ => null
        };
        if (name is null)
        {
            return;
        }
        m_target = reference;
        m_buffer = name;
        m_originalName = name;
        m_requestFocus = true;
    }

    internal bool IsEditing(IdentityObject target)
        => m_target is EditorObjectReference reference && target.identity.runtimeIdentity == reference.runtimeIdentity;

    internal void Draw(InlineRenamePresentation presentation)
    {
        InlineRenameResult result = EditorUI.current.widgets.InlineRename(
            presentation.id,
            ref m_buffer,
            ref m_requestFocus,
            presentation.rowHeight,
            presentation.bufferSize,
            presentation.width
        );
        if (result == InlineRenameResult.Cancel)
        {
            Cancel();
        }
        else if (result is InlineRenameResult.Commit or InlineRenameResult.FocusLost)
        {
            Commit();
        }
    }

    internal void Commit()
    {
        EditorObjectReference? pending = m_target;
        string buffer = m_buffer;
        string previous = m_originalName;
        Cancel();
        if (pending is not EditorObjectReference reference
            || !interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
            || target?.identity.persistentID != reference.persistentID
        ) {
            return;
        }
        string name = string.IsNullOrWhiteSpace(buffer) ? target is GameScene ? "Scene" : "GameObject" : buffer.Trim();
        if (!string.Equals(previous, name, StringComparison.Ordinal))
        {
            _ = interactions.Execute(interactions.CreateRequest(SceneActionIDs.C_RENAME, name, [reference]));
        }
    }

    internal void Cancel()
    {
        m_target = null;
        m_buffer = string.Empty;
        m_originalName = string.Empty;
        m_requestFocus = false;
    }
}
