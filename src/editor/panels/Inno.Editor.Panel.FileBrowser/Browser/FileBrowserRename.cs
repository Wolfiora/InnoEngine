using System;
using Inno.Assets.Pipeline;
using Inno.Core.Events;
using Inno.Core.Identity;
using Inno.Editor.Assets;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Core;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Interactions;

using EditorUI = Inno.Editor.ImGui.EditorUISession;

namespace Inno.Editor.Panel.FileBrowser;

internal sealed class FileBrowserRename(AssetBrowserModule assets)
{
    private EventHub? m_events;
    private EditorObjectReference? m_target;
    private EditorObjectReference? m_created;
    private string m_buffer = string.Empty;
    private bool m_requestFocus;
    private FileBrowserPresentation m_lastPresentation = FileBrowserPresentation.List;
    private FileBrowserPresentation m_activePresentation;

    internal RuntimeIdentity? activeTarget => m_target?.runtimeIdentity;

    internal void Attach()
    {
        m_events = assets.edits.interactions.events.CreateHub();
        m_events.Listen<EditorActionCompletedEvent>(OnActionCompleted);
        m_events.Listen<EditorOperationPreparingEvent>(_ => Commit(false));
    }

    internal void Detach()
    {
        m_events?.Dispose();
        m_events = null;
        Reset();
    }

    internal void Reset()
    {
        m_created = null;
        Cancel();
    }

    internal void Update(EditorContext context)
    {
        EditorObjectReference? created = m_created;
        m_created = null;
        if (created is EditorObjectReference reference
            && assets.edits.interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
            && target?.identity.persistentID == reference.persistentID
        ) {
            EditorInteraction interaction = assets.edits.interactions.For(FileBrowserInteractionIDs.C_AREA, target);
            _ = interaction.Select();
            _ = interaction.Execute(FileBrowserInteractionIDs.C_RENAME_INPUT);
            if (target is AssetFileEntry { isDirectory: false })
            {
                _ = interaction.Execute("editor/open-panel", "scene.inspector");
            }
        }
        if (ResolveTarget() is null)
        {
            Cancel();
        }
    }

    internal void MarkInteraction(FileBrowserPresentation presentation) => m_lastPresentation = presentation;

    internal bool IsEditing(
        EditorContext context,
        string relativePath,
        FileBrowserPresentation presentation
    ) {
        Update(context);
        return ResolveTarget() is AssetFileEntry target
               && m_activePresentation == presentation
               && string.Equals(target.assetPath.ToString(), relativePath, StringComparison.Ordinal);
    }

    internal void Draw(
        EditorContext context,
        string id,
        string relativePath,
        FileBrowserPresentation presentation,
        float width,
        float rowHeight
    ) {
        if (!IsEditing(context, relativePath, presentation))
        {
            return;
        }
        InlineRenameResult result = EditorUI.current.widgets.InlineRename(
            id,
            ref m_buffer,
            ref m_requestFocus,
            MathF.Max(1f, rowHeight),
            512,
            MathF.Max(1f, width)
        );
        if (result == InlineRenameResult.Cancel)
        {
            Cancel();
        }
        else if (result is InlineRenameResult.Commit or InlineRenameResult.FocusLost)
        {
            Commit(result == InlineRenameResult.Commit);
        }
    }

    private void OnActionCompleted(EditorActionCompletedEvent completed)
    {
        if (completed.isPresentation
            && completed.action is AssetActionIDs.C_CREATE_ASSET or AssetActionIDs.C_CREATE_FOLDER
            && completed.result.objects.Count == 1
        ) {
            m_created = completed.result.objects[0];
            return;
        }
        if (!completed.isPresentation
            || completed.action != FileBrowserInteractionIDs.C_RENAME_INPUT
            || completed.result.objects.Count != 1
        ) {
            return;
        }
        m_target = completed.result.objects[0];
        if (ResolveTarget() is not AssetFileEntry target)
        {
            Cancel();
            return;
        }
        m_buffer = FileBrowserUtility.GetEditableName(target.name, target.isDirectory);
        m_requestFocus = true;
        m_activePresentation = m_lastPresentation;
    }

    private void Commit(bool keepActiveWhenInvalid)
    {
        EditorObjectReference? pending = m_target;
        string buffer = m_buffer;
        AssetFileEntry? target = ResolveTarget();
        Cancel();
        if (target is null || pending is not EditorObjectReference reference)
        {
            return;
        }
        EditorInteractions interactions = assets.edits.interactions;
        EditorActionRequest request = interactions.CreateRequest(AssetActionIDs.C_RENAME, buffer, [reference]);
        EditorActionResult result = interactions.Execute(request);
        if (!result.succeeded && keepActiveWhenInvalid)
        {
            m_target = reference;
            m_buffer = buffer;
            m_requestFocus = true;
        }
    }

    private void Cancel()
    {
        m_target = null;
        m_buffer = string.Empty;
        m_requestFocus = false;
    }

    private AssetFileEntry? ResolveTarget()
        => m_target is EditorObjectReference reference
           && assets.edits.interactions.TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
           && target?.identity.persistentID == reference.persistentID ? target as AssetFileEntry : null;
}

internal enum FileBrowserPresentation
{
    Tree,
    List,
    Grid
}
