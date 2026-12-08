using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Avalonia.Controls;
using Avalonia.Layout;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

using DockSide = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private Window? m_extensionDialog;
    private EditorModalExtension? m_dialogExtension;
    private EditorPanelContent? m_dialogContent;
    private Control? m_dialogBody;

    private void AdvanceExtensionDialog(
        EditorContext context,
        IReadOnlyList<EditorModalExtension> modals
    ) {
        if (m_extensionDialog is { } current)
        {
            if (m_dialogExtension is not { } extension || !modals.Contains(extension)
                || m_dialogBody is not { } body
                || !ReferenceEquals(extension.PrepareContent(context, ContentBounds(body)), m_dialogContent)
                || !ReferenceEquals(extension.DrawContent(context), m_dialogContent)
            ) {
                current.Close();
            }
            return;
        }

        if (dialogOwner is not { } owner)
        {
            return;
        }

        foreach (EditorModalExtension modal in modals)
        {
            if (modal.TryGetPresentation(out EditorModalExtension.Presentation policy) && policy.isVisible
                && modal.PrepareContent(
                    context,
                    policy.canResize && policy.initialSize.X > 0 && policy.initialSize.Y > 0 ? null : ContentBounds(owner)
                ) is { } content
            ) {
                ShowExtensionDialog(owner, modal, content, policy);
                return;
            }
        }
    }

    private void ShowExtensionDialog(
        Window owner,
        EditorModalExtension extension,
        EditorPanelContent content,
        EditorModalExtension.Presentation policy
    ) {
        var dialog = new Window
        {
            Classes = { "editor-dialog" },
            Title = extension.title,
            CanResize = policy.canResize,
            MinWidth = policy.minimumSize.X,
            MinHeight = policy.minimumSize.Y,
            MaxWidth = Math.Max(owner.Bounds.Width, Math.Max(policy.minimumSize.X, policy.initialSize.X)),
            MaxHeight = Math.Max(owner.Bounds.Height, Math.Max(policy.minimumSize.Y, policy.initialSize.Y)),
            SizeToContent = (policy.initialSize.X > 0, policy.initialSize.Y > 0) switch
            {
                (true, true) => SizeToContent.Manual,
                (true, false) => SizeToContent.Height,
                (false, true) => SizeToContent.Width,
                _ => SizeToContent.WidthAndHeight
            }
        };
        if (policy.initialSize.X > 0)
        {
            dialog.Width = policy.initialSize.X;
        }
        if (policy.initialSize.Y > 0)
        {
            dialog.Height = policy.initialSize.Y;
        }

        StackPanel items = AvaloniaContentControls.Create(content, m_interactions, m_fileBrowser.ResolveDraggedAsset);
        Control body = policy.allowScrolling ? new ScrollViewer { Content = items } : items;
        body.Classes.Add("dialog-body");
        var close = new Button { Content = "Close", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (
            _,
            _
        ) => dialog.Close();
        var footer = new Border { Classes = { "dialog-footer" }, Child = close };
        DockPanel.SetDock(footer, DockSide.Bottom);
        dialog.Content = new DockPanel { Children = { footer, body } };

        m_extensionDialog = dialog;
        m_dialogExtension = extension;
        m_dialogContent = content;
        m_dialogBody = body;
        dialog.Closed += (
            _,
            _
        ) => RetireExtensionDialog(dialog);
        ShowWorkspaceWindow(dialog, owner, policy.blocksInteraction, () => RetireExtensionDialog(dialog));
    }

    private void RetireExtensionDialog(Window dialog)
    {
        if (!ReferenceEquals(dialog, m_extensionDialog))
        {
            return;
        }
        EditorModalExtension? extension = m_dialogExtension;
        EditorPanelContent? content = m_dialogContent;
        m_extensionDialog = null;
        m_dialogExtension = null;
        m_dialogContent = null;
        m_dialogBody = null;
        dialog.Content = null;
        if (content is not null)
        {
            extension?.CloseContent(content);
        }
    }

    private static Vector2 ContentBounds(Control control)
        => new((float)Math.Max(1, control.Bounds.Width), (float)Math.Max(1, control.Bounds.Height));
}
