using System;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;
using Inno.Platform;

namespace Inno.Editor.SettingsEditing;

[EditorModule("editor-frame-pacing", order: 20)]
internal sealed class EditorFramePacingModule(
    EditorSettings settings,
    FramePacingOptions pacing
) : EditorModule
{
    private readonly VerticalSyncSetting m_verticalSyncSetting = new();
    private readonly MaximumFrameRateSetting m_maximumFrameRateSetting = new();
    private IDisposable? m_settingsSubscription;

    /// <summary>
    /// Initializes this feature when its owning runtime becomes active.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        Apply(settings);
        m_settingsSubscription = settings.ListenChanges(Apply);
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
        pacing.verticalSync = m_verticalSyncSetting.Get(current.Get(VerticalSyncSetting.PATH));
        pacing.maximumFrameRate = m_maximumFrameRateSetting.Get(current.Get(MaximumFrameRateSetting.PATH));
    }
}
