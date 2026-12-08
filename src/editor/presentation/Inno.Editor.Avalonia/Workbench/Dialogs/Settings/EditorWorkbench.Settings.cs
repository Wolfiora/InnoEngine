using System;
using Avalonia.Controls;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class EditorWorkbench
{
    private AvaloniaSettingsWindow? m_settingsWindow;
    private long m_settingsRevision;

    private void AdvanceSettings()
    {
        if (!m_interactions.TryGetModule(out SettingsWindowModule? module) || module is null
            || !m_interactions.TryGetModule(out EditorTypeIcons? icons) || icons is null
        ) {
            return;
        }
        module.RefreshIfCatalogChanged();
        if (m_settingsWindow is { } window && m_settingsRevision != module.sessionRevision)
        {
            window.Close();
        }
        if (m_settingsWindow is null && module.session is { } session
            && dialogOwner is Window owner
        ) {
            long revision = module.sessionRevision;
            var dialog = new AvaloniaSettingsWindow(
                session,
                icons,
                m_interactions,
                m_fileBrowser.ResolveDraggedAsset,
                m_pending.Enqueue
            );
            m_settingsRevision = revision;
            m_settingsWindow = dialog;
            // File must stay interactive so it can start an asset drag into Settings.
            dialog.Closed += (
                _,
                _
            ) =>
            {
                if (module.sessionRevision == revision && module.isVisible)
                {
                    module.Close();
                }
                if (ReferenceEquals(m_settingsWindow, dialog))
                {
                    m_settingsWindow = null;
                }
            };
            try
            {
                dialog.Show(owner);
            }
            catch (InvalidOperationException exception)
            {
                module.FailPresentation();
                dialog.Close();
                m_settingsWindow = null;
                Status.Text = exception.Message;
            }
        }
        m_settingsWindow?.RefreshAssetIconFields();
    }
}
