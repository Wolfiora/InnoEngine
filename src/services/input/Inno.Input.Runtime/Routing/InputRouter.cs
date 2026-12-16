using System;
using System.Collections.Generic;
using Inno.Core.Identity;

namespace Inno.Input.Runtime;

/// <summary>
/// Routes each session to its selected input source on the application owner thread.
/// </summary>
public sealed class InputRouter
{
    private readonly Dictionary<IdentityDomainID, Func<IInputBackend>> m_sources = [];

    /// <summary>
    /// Binds one session to a borrowed source before its input module starts.
    /// </summary>
    /// <param name="domain">
    /// The session's identity domain.
    /// </param>
    /// <param name="createBackend">
    /// Opens a connection owned by the input module.
    /// </param>
    /// <returns>
    /// A registration to release after the session's modules stop, including on startup failure.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The domain is invalid.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The connection factory is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// This session already has an input source.
    /// </exception>
    public IDisposable Register(
        IdentityDomainID domain,
        Func<IInputBackend> createBackend
    ) {
        if (!domain.isValid) throw new ArgumentException("Input requires a valid identity domain.", nameof(domain));
        ArgumentNullException.ThrowIfNull(createBackend);
        if (!m_sources.TryAdd(domain, createBackend))
        {
            throw new InvalidOperationException($"Input is already registered for session domain '{domain}'.");
        }
        return new Registration(this, domain);
    }

    internal IInputBackend Connect(IdentityDomainID domain)
    {
        if (!m_sources.TryGetValue(domain, out Func<IInputBackend>? createBackend))
        {
            throw new InvalidOperationException($"No input source is registered for session domain '{domain}'.");
        }
        return createBackend();
    }

    private sealed class Registration(
        InputRouter owner,
        IdentityDomainID domain
    ) : IDisposable
    {
        private InputRouter? m_owner = owner;

        /// <summary>
        /// Detaches the source without closing connections already owned by input modules.
        /// </summary>
        public void Dispose()
        {
            m_owner?.m_sources.Remove(domain);
            m_owner = null;
        }
    }
}
