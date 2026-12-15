using System;
using Inno.Editor.Core;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.Settings;

namespace Inno.Editor.SettingsEditing;

[EditorModule("diagnostics-logging", order = int.MinValue)]
internal sealed class LoggingModule : EditorModule
{
    private IEditorConsole m_console = default!;
    private EditorSettings m_settings = default!;
    private IDisposable? m_settingsSubscription;

    /// <summary>
    /// Initializes this feature after its owning runtime has activated all required services.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        IEditorConsole console = context.services.Get<IEditorConsole>();
        EditorSettings settings = context.modules.Get<EditorSettings>();
        m_settings = settings;
        m_console = console;
        ApplySettings(m_settings);
        m_settingsSubscription = m_settings.ListenChanges(ApplySettings);
    }

    /// <summary>
    /// Stops this feature before its owning runtime releases generation-scoped services.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    protected override void OnStop(EditorContext context) => m_settingsSubscription?.Dispose();

    /// <summary>
    /// Releases resources retained by this feature after it has stopped.
    /// </summary>
    protected override void OnDispose() => m_settingsSubscription?.Dispose();

    private void ApplySettings(EditorSettings settings)
        => m_console.clearOnPlay = ClearConsoleOnPlaySetting.Get(settings.Get(ClearConsoleOnPlaySetting.PATH));
}
