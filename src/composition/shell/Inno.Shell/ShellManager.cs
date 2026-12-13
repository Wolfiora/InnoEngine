using System;

namespace Inno.Shell;

/// <summary>
/// Process singleton for the lifetime of an active Shell, including startup and retirement.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Shell.Tests.ShellLifecycleTests"/>
/// Every assembly load context shares the default application domain. Only the opaque registration
/// crosses that boundary, so a failed retirement cannot root a collectible assembly or product graph.
/// </remarks>
internal sealed class ShellManager
{
    private const string REGISTRATION = "Inno.Shell.Active";
    private readonly object m_registration = new();

    private ShellManager() {}

    internal void Release()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (!ReferenceEquals(AppContext.GetData(REGISTRATION), m_registration))
            {
                throw new InvalidOperationException("The Shell registration is no longer current.");
            }
            AppContext.SetData(REGISTRATION, null);
        }
    }

    internal static ShellManager Acquire()
    {
        lock (AppDomain.CurrentDomain)
        {
            if (AppContext.GetData(REGISTRATION) is not null)
            {
                throw new InvalidOperationException("Another Shell already owns this process.");
            }
            var manager = new ShellManager();
            AppContext.SetData(REGISTRATION, manager.m_registration);
            return manager;
        }
    }
}
