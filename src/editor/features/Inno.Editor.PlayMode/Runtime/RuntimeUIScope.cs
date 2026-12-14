using System;
using Inno.Runtime;
using Inno.UI.Runtime;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Binds a Preview or Play session's own game UI runtime while the Editor advances it, as the Player does for its session.
/// </summary>
internal readonly ref struct RuntimeUIScope
{
    private readonly IDisposable? m_scope;

    internal RuntimeUIScope(RuntimeSession session)
    {
        m_scope = session.subsystems.TryGetSubsystem(out UIRuntime? ui) ? ui!.EnterExecutionScope() : null;
    }

    /// <summary>
    /// Restores the previous UI execution context, if this session supplied a UI runtime.
    /// </summary>
    public void Dispose() => m_scope?.Dispose();
}
