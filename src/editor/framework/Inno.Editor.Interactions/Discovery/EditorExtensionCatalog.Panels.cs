using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorExtensionCatalog
{
    internal bool TryTogglePanel(string panelID)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        Snapshot snapshot = extensions;
        for (int i = 0; i < snapshot.panels.Length; i++)
        {
            PanelRegistration registration = snapshot.panels[i];
            if (!string.Equals(registration.attribute.id, panelID, StringComparison.Ordinal)
                || snapshot.quarantinedPanels.Contains(registration.panel)
            ) {
                continue;
            }

            registration.panel.SetOpen(!registration.panel.isOpen);
            if (registration.panel.isOpen)
            {
                m_pendingPanelFocus.Add(panelID);
            }
            else
            {
                m_pendingPanelFocus.Remove(panelID);
            }
            return true;
        }

        return false;
    }

    internal IReadOnlyList<EditorPanelAttribute> GetPanelDeclarations() => extensions.panelDeclarations;

    internal IReadOnlyList<EditorPanelAttribute> GetPanelDeclarations<TPanel>()
        where TPanel : EditorPanel
    {
        Snapshot snapshot = extensions;
        return Array.AsReadOnly(
            snapshot.panels
                .Where(registration => registration.panel is TPanel && !snapshot.quarantinedPanels.Contains(registration.panel))
                .Select(static registration => registration.attribute)
                .ToArray()
        );
    }

    internal IReadOnlyList<EditorPanelSnapshot> CapturePanels(
        int offset,
        int count
    ) {
        Snapshot snapshot = extensions;
        return Array.AsReadOnly(
            snapshot.panels
                .OrderBy(static registration => registration.attribute.id, StringComparer.Ordinal)
                .Skip(offset)
                .Take(count)
                .Select(registration => new EditorPanelSnapshot(
                    registration.attribute.id,
                    registration.attribute.title,
                    registration.panel.isOpen,
                    registration.panel.isClosing,
                    snapshot.attachedPanels.Contains(registration.panel) && !snapshot.quarantinedPanels.Contains(registration.panel)
                ))
                .ToArray()
        );
    }

    internal bool TryGetPanelState(
        string panelID,
        out bool isOpen,
        out bool isClosing
    ) {
        Snapshot snapshot = extensions;
        foreach (PanelRegistration registration in snapshot.panels)
        {
            if (registration.attribute.id != panelID || snapshot.quarantinedPanels.Contains(registration.panel))
            {
                continue;
            }
            isOpen = registration.panel.isOpen;
            isClosing = registration.panel.isClosing;
            return true;
        }

        isOpen = false;
        isClosing = false;
        return false;
    }

    internal bool TryOpenPanel(string panelID)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        Snapshot snapshot = extensions;
        for (int i = 0; i < snapshot.panels.Length; i++)
        {
            PanelRegistration registration = snapshot.panels[i];
            if (!string.Equals(registration.attribute.id, panelID, StringComparison.Ordinal)
                || snapshot.quarantinedPanels.Contains(registration.panel)
            ) {
                continue;
            }

            registration.panel.SetOpen(true);
            m_pendingPanelFocus.Add(panelID);
            return true;
        }

        return false;
    }

    internal bool TryClosePanel(string panelID)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(panelID);
        Snapshot snapshot = extensions;
        for (int i = 0; i < snapshot.panels.Length; i++)
        {
            PanelRegistration registration = snapshot.panels[i];
            if (!string.Equals(registration.attribute.id, panelID, StringComparison.Ordinal)
                || snapshot.quarantinedPanels.Contains(registration.panel)
            ) {
                continue;
            }

            registration.panel.SetOpen(false);
            m_pendingPanelFocus.Remove(panelID);
            return true;
        }

        return false;
    }

    internal bool TakePanelFocusRequest(string panelID) => m_pendingPanelFocus.Remove(panelID);
}
