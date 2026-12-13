using System;
using System.Runtime.Loader;
using System.Threading;

namespace Inno.Core.Identity;

/// <summary>
/// Issues non-reusable identity domains for the process lifetime.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Identity.Tests.IdentityAllocatorTests"/>
/// Only the default load context can own the counter. Other contexts must share the Core assembly.
/// </remarks>
public sealed class IdentityDomainManager
{
    private readonly Lock m_sync = new();
    private int m_lastDomainID;

    private IdentityDomainManager()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(IdentityDomainManager).Assembly) != AssemblyLoadContext.Default)
        {
            throw new InvalidOperationException("The identity domain owner must be shared from the default load context.");
        }
    }

    /// <summary>
    /// Gets the process owner shared by runtime identities and opaque playback handles.
    /// </summary>
    public static IdentityDomainManager instance { get; } = new();

    /// <summary>
    /// Reserves a unique domain for one owner without retaining the owner itself.
    /// </summary>
    /// <returns>
    /// A nonzero identifier that remains reserved after the owner has retired.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The process has exhausted its domain identifiers.
    /// </exception>
    public IdentityDomainID Allocate()
    {
        lock (m_sync)
        {
            if (m_lastDomainID == int.MaxValue)
            {
                throw new InvalidOperationException("The process exhausted available identity domains.");
            }

            return new IdentityDomainID(++m_lastDomainID);
        }
    }
}
