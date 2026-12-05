using System;
using Inno.Runtime;
using Inno.UI.Runtime;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Binds a Preview or Play session's own game UI runtime while the Editor advances it, as the Player does for its session.
/// </summary>
internal static class RuntimeUIScope
{
    internal static IDisposable? Enter(RuntimeSession session)
        => session.subsystems.TryGetSubsystem(out UIRuntime? ui) ? ui!.EnterExecutionScope() : null;
}
