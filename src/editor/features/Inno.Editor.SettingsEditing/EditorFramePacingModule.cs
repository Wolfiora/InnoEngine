using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;
using Inno.Platform;

namespace Inno.Editor.SettingsEditing;

[EditorModule("editor-frame-pacing", order = 20)]
internal sealed class EditorFramePacingModule : EditorModule
{
    private EditorSettings m_settings = null!;
    private FramePacingOptions m_pacing = null!;
    private IDisposable? m_settingsSubscription;

    /// <summary>
    /// Initializes this feature when its owning runtime becomes active.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        m_settings = context.modules.Get<EditorSettings>();
        m_pacing = context.services.Get<FramePacingOptions>();
        Apply(m_settings);
        m_settingsSubscription = m_settings.ListenChanges(Apply);
    }

    /// <summary>
    /// Stops this feature before its owning runtime releases the active generation.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStop(EditorContext context) => m_settingsSubscription?.Dispose();

    private void Apply(EditorSettings current)
    {
        m_pacing.verticalSync = VerticalSyncSetting.Get(current.Get(VerticalSyncSetting.PATH));
        m_pacing.maximumFrameRate = MaximumFrameRateSetting.Get(current.Get(MaximumFrameRateSetting.PATH));
    }
}
