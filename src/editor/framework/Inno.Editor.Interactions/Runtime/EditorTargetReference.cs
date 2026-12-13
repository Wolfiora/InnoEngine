using System;
using Inno.Core.Identity;

namespace Inno.Editor.Interactions;

internal sealed class EditorTargetReference
{
    private readonly object? m_value;
    private readonly WeakReference<object>? m_target;

    internal EditorTargetReference(object? value)
    {
        if (value is IdentityObject target)
        {
            RuntimeIdentity runtime = target.identity.runtimeIdentity
                ?? throw new InvalidOperationException("An editor interaction target must belong to a live identity domain.");
            this.runtimeIdentity = runtime;
            this.persistentID = target.identity.persistentID;
            return;
        }

        if (value is null or string or decimal or Guid or DateTime or DateTimeOffset
            or DateOnly or TimeOnly or TimeSpan or Half or Int128 or UInt128
        ) {
            m_value = value;
            return;
        }
        Type type = value.GetType();
        if (type.IsPrimitive || type.IsEnum && !type.IsCollectible)
        {
            m_value = value;
            return;
        }
        // A host-defined struct can still contain extension objects; boxing does not make it neutral.
        m_target = new WeakReference<object>(value);
    }

    internal RuntimeIdentity? runtimeIdentity { get; }
    internal Guid persistentID { get; }

    internal object? Resolve(EditorInteractions interactions)
    {
        if (runtimeIdentity is RuntimeIdentity runtime)
        {
            return interactions.TryResolveIdentity(runtime, out IdentityObject? target) ? target : null;
        }
        return m_target is not null ? m_target.TryGetTarget(out object? value) ? value : null : m_value;
    }

    internal EditorTargetReference Rebind(EditorInteractions interactions)
    {
        if (runtimeIdentity is not RuntimeIdentity runtime || interactions.TryResolveIdentity(runtime, out _))
        {
            return this;
        }
        if (interactions.TryResolveIdentity(runtime.domainID, persistentID, out IdentityObject? replacement) && replacement is not null)
        {
            return new EditorTargetReference(replacement);
        }

        return this;
    }

    internal bool Matches(
        EditorInteractions interactions,
        object? target
    ) {
        if (target is IdentityObject identity && runtimeIdentity is RuntimeIdentity runtime)
        {
            return identity.identity.runtimeIdentity == runtime;
        }
        return Equals(Resolve(interactions), target);
    }
}
