using System;
using System.Runtime.Loader;
using System.Threading;

namespace Inno.Core.Events;

/// <summary>
/// Owns per-thread dispatch stacks for the process lifetime. Only active callbacks retain events.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Events.Tests.EventDispatcherBehaviorTests"/>
/// </remarks>
internal sealed class EventDispatchManager
{
    private readonly ThreadLocal<Event.HubFrameStack> m_frames = new(static () => new Event.HubFrameStack(4));

    private EventDispatchManager()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(EventDispatchManager).Assembly) != AssemblyLoadContext.Default)
        {
            throw new InvalidOperationException("Dispatch must use the shared Core Events assembly.");
        }
    }

    internal static EventDispatchManager instance { get; } = new();

    internal Event.HubFrameStack frames => m_frames.Value!;
}
