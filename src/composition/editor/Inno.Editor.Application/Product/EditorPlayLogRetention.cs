using System;
using Inno.Core.Logging;
using Inno.Editor.Core;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;

namespace Inno.Editor.Application;

[EditorModule("play-log-retention", order = 221)]
internal sealed class EditorPlayLogRetention : EditorModule
{
    private IEditorPlayMode m_playMode = null!;
    private IEditorConsole m_console = null!;
    private LogRouter m_logs = null!;
    private IDisposable? m_subscription;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_playMode = context.modules.Get<IEditorPlayMode>();
        m_console = context.services.Get<IEditorConsole>();
        m_logs = context.services.Get<LogRouter>();
        m_subscription = m_playMode.ListenStateChanges(OnPlayStateChanged);
    }

    /// <inheritdoc/>
    protected override void OnStop(EditorContext context)
    {
        m_subscription?.Dispose();
        m_subscription = null;
    }

    /// <inheritdoc/>
    protected override void OnDispose() => m_subscription?.Dispose();

    private void OnPlayStateChanged(EditorPlayModeState state)
    {
        if (state == EditorPlayModeState.Compiling && m_console.clearOnPlay)
        {
            m_logs.Flush();
            m_console.Clear();
        }
    }
}
