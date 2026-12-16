using System;
using System.Collections.Generic;
using Inno.Core.Identity;
using Inno.Scripting.Api;

namespace Inno.Editor.Interactions;

internal sealed partial class EditorInteractions
{
    private readonly Dictionary<IdentityDomainID, Func<EditorObjectReference, bool>> m_projectedDomains = [];

    /// <inheritdoc/>
    public IDisposable RegisterProjectedDomain(
        IdentityDomainID domain,
        Func<EditorObjectReference, bool> contains
    ) {
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(m_identityDomainsRetired, this);
        ArgumentNullException.ThrowIfNull(contains);
        if (!domain.isValid || m_identityDomains.ContainsKey(domain) || !m_projectedDomains.TryAdd(domain, contains))
        {
            throw new ArgumentException("The projection requires an unused identity domain.", nameof(domain));
        }
        return new IdentityDomainLease(this, domain);
    }

    /// <inheritdoc/>
    public bool TrySetSelection(
        IReadOnlyList<EditorObjectReference> references,
        EditorObjectReference? anchor
    ) {
        ArgumentNullException.ThrowIfNull(references);
        PrepareOperation();
        var targets = new EditorTargetReference[references.Count];
        for (int index = 0; index < references.Count; index++)
        {
            if (ResolveReference(references[index]) is not { } target)
            {
                return false;
            }
            targets[index] = EditorTargetReference.Capture(target);
        }
        object? anchorTarget = anchor is { } address ? ResolveReference(address) : null;
        if (anchor.HasValue && anchorTarget is null)
        {
            return false;
        }
        selection.Replace(targets, anchorTarget is null ? null : EditorTargetReference.Capture(anchorTarget));
        return true;
    }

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
        foreach (IdentityDomainID candidate in m_projectedDomains.Keys)
        {
            if (candidate.value == domain)
            {
                var projected = new EditorObjectReference(new RuntimeIdentity(candidate, runtimeID), persistentID);
                if (IsProjectedReference(projected))
                {
                    reference = projected;
                    return true;
                }
                break;
            }
        }
        return false;
    }

    internal object? ResolveReference(EditorObjectReference reference)
    {
        if (TryResolveIdentity(reference.runtimeIdentity, out IdentityObject? target)
            && target!.identity.persistentID == reference.persistentID
        ) {
            return target;
        }
        return IsProjectedReference(reference) ? reference : null;
    }

    internal bool IsProjectedReference(EditorObjectReference reference)
        => m_projectedDomains.TryGetValue(reference.runtimeIdentity.domainID, out var contains) && contains(reference);
}
