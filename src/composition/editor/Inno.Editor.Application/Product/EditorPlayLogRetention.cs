using System;
using Inno.Core.Logging;
using Inno.Editor.Core;
using Inno.Editor.Diagnostics;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;

namespace Inno.Editor.Application;

[EditorModule("play-log-retention", order = 221)]
internal sealed class EditorPlayLogRetention(
    IEditorPlayMode playMode,
    IEditorConsole console,
    LogRouter logs
) : EditorModule
{
    private IDisposable? m_subscription;

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context) => m_subscription = playMode.ListenStateChanges(OnPlayStateChanged);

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
        if (state == EditorPlayModeState.Compiling && console.clearOnPlay)
        {
            logs.Flush();
            console.Clear();
        }
    }
}
