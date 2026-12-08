using System;
using Inno.Core.Identity;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    /// <summary>
    /// Validates a transport address against this Editor's registered identity domains without creating a domain or rebinding a target.
    /// </summary>
    /// <param name="domain">
    /// The process-local domain number captured by this session's query.
    /// </param>
    /// <param name="runtimeID">
    /// The exact generation-safe runtime address.
    /// </param>
    /// <param name="persistentID">
    /// The captured persistent identity, checked against the resolved object.
    /// </param>
    /// <param name="reference">
    /// Receives a validated neutral reference, or default when unavailable.
    /// </param>
    /// <returns>
    /// True only for the same live object in this Editor's current domain set.
    /// </returns>
    /// <remarks>
    /// Call on the active Editor owner thread after validating the transport session. No target instance escapes this operation.
    /// </remarks>
    [ScriptingApiIgnore]
    public bool TryResolveObjectReference(
        int domain,
        int runtimeID,
        Guid persistentID,
        out EditorObjectReference reference
    ) {
        EnsureActionOwner();
        reference = default;
        if (domain <= 0 || runtimeID <= 0 || persistentID == Guid.Empty)
        {
            return false;
        }
        foreach (IdentityDomainID candidate in m_identityDomains.Keys)
        {
            if (candidate.value != domain)
            {
                continue;
            }
            var address = new RuntimeIdentity(candidate, runtimeID);
            if (!TryResolveIdentity(address, out IdentityObject? target) || target!.identity.persistentID != persistentID)
            {
                return false;
            }
            reference = new EditorObjectReference(address, persistentID);
            return true;
        }
        return false;
    }
}
