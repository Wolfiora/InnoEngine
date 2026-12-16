using System;
using System.Collections.Generic;
using Inno.Core.Execution;

namespace Inno.Core.Identity;

/// <summary>
/// Owns the persistent-to-runtime identity map for one isolated runtime session.
/// </summary>
public sealed class IdentityAllocator : IDisposable
{
    private readonly IdentityRegistry m_registry;
    private readonly object m_observerSync = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action<IdentityObject>> m_objectUnregistered = new();

    /// <summary>
    /// Creates an isolated runtime identity domain.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown if the process exhausts the available identity-domain values.
    /// </exception>
    public IdentityAllocator()
    {
        this.domainID = IdentityDomainManager.instance.Allocate();
        m_registry = new IdentityRegistry(domainID);
    }

    /// <summary>
    /// Gets a value indicating whether a live allocator is bound to the current execution scope.
    /// </summary>
    public static bool hasCurrent
        => ExecutionBindingManager.instance.TryGet<BindingKey, IdentityAllocator>(out IdentityAllocator? allocator)
           && !allocator.m_registry.retired;

    /// <summary>
    /// Gets whether this live allocator owns the calling execution scope.
    /// </summary>
    public bool isCurrent
        => ExecutionBindingManager.instance.TryGet<BindingKey, IdentityAllocator>(out IdentityAllocator? allocator)
           && ReferenceEquals(allocator, this) && !m_registry.retired;

    /// <summary>
    /// Gets the allocator bound to the current asynchronous execution context.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the caller is outside a runtime session execution scope.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The allocator has retired.
    /// </exception>
    public static IdentityAllocator current
    {
        get
        {
            IdentityAllocator allocator = ExecutionBindingManager.instance.Resolve<BindingKey, IdentityAllocator>();
            if (allocator.m_registry.retired)
            {
                throw new ObjectDisposedException(nameof(IdentityAllocator));
            }
            return allocator;
        }
    }

    /// <summary>
    /// Gets the number of currently registered identity entries.
    /// </summary>
    /// <remarks>
    /// Registry entries are weak. An entry whose object has been collected may remain counted until a lookup
    /// or registration observes and removes it. This property is not a strong-reference count or a liveness test.
    /// </remarks>
    public int count => m_registry.count;

    /// <summary>
    /// Gets the process-unique domain that qualifies every runtime identity allocated here.
    /// </summary>
    public IdentityDomainID domainID { get; }

    /// <summary>
    /// Occurs after an object has been permanently removed from this allocator.
    /// </summary>
    /// <remarks>
    /// Every observer is invoked. Multiple observer failures are reported as one
    /// <see cref="AggregateException"/> after notification completes.
    /// </remarks>
    public event Action<IdentityObject>? objectUnregistered
    {
        add
        {
            lock (m_observerSync)
            {
                ObjectDisposedException.ThrowIf(m_registry.retired, this);
                m_objectUnregistered.Add(value);
            }
        }
        remove
        {
            lock (m_observerSync)
            {
                m_objectUnregistered.Remove(value);
            }
        }
    }

    /// <summary>
    /// Binds this allocator to the current asynchronous execution context until the returned scope is disposed.
    /// </summary>
    /// <returns>
    /// A strict last-in-first-out scope owned by the caller.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when scopes are disposed out of order.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The allocator has retired.
    /// </exception>
    public IDisposable EnterScope()
    {
        ObjectDisposedException.ThrowIf(m_registry.retired, this);
        return ExecutionBindingManager.instance.Enter<BindingKey, IdentityAllocator>(this);
    }

    /// <summary>
    /// Registers an object and assigns its session-local runtime identity.
    /// </summary>
    /// <param name="obj">
    /// The identity object owned by this runtime session.
    /// </param>
    /// <param name="persistentID">
    /// An optional persistent identity override. When omitted, the object's existing persistent identity is retained.
    /// An empty resolved identity is replaced with a newly generated identity.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the object was newly registered; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="obj"/> is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a different live object is already registered with the resolved persistent identity.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The allocator has retired.
    /// </exception>
    public bool Register(
        IdentityObject obj,
        Guid? persistentID = null
    ) => m_registry.Register(obj, persistentID);

    /// <summary>
    /// Assigns a persistent identity to a detached object without allocating a runtime identity.
    /// </summary>
    /// <param name="obj">
    /// The detached identity object to initialize.
    /// </param>
    /// <param name="persistentID">
    /// The non-empty persistent identity to assign.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="obj"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="persistentID"/> is empty.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the object already has a live runtime identity.
    /// </exception>
    public void InitializePersistentIdentity(
        IdentityObject obj,
        Guid persistentID
    ) {
        ObjectDisposedException.ThrowIf(m_registry.retired, this);
        ArgumentNullException.ThrowIfNull(obj);
        if (persistentID == Guid.Empty)
        {
            throw new ArgumentException("A detached persistent identity cannot be empty.", nameof(persistentID));
        }
        if (obj.identity.runtimeID is not null)
        {
            throw new InvalidOperationException("A registered identity object cannot be reinitialized.");
        }
        obj.SetIdentity(new Identity(persistentID));
    }

    /// <summary>
    /// Removes an object from this session and notifies every unregistration observer.
    /// </summary>
    /// <param name="obj">
    /// The identity object to remove.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the object was registered; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="obj"/> is null.
    /// </exception>
    /// <exception cref="AggregateException">
    /// Thrown after removal when one or more observers fail.
    /// </exception>
    public bool Unregister(IdentityObject obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (!m_registry.Unregister(obj))
        {
            return false;
        }
        Action<IdentityObject>? handlers;
        lock (m_observerSync)
        {
            handlers = m_objectUnregistered.snapshot;
        }
        if (handlers is null)
        {
            return true;
        }
        List<Exception>? failures = null;
        foreach (Delegate handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<IdentityObject>)handler)(obj);
            }
            catch (Exception exception)
            {
                failures ??= [];
                failures.Add(exception);
            }
        }
        if (failures is not null)
        {
            throw new AggregateException("One or more identity unregistration observers failed.", failures);
        }
        return true;
    }

    /// <summary>
    /// Resolves a registered object by its session-local runtime identity.
    /// </summary>
    /// <typeparam name="TIdentity">
    /// The required identity object contract.
    /// </typeparam>
    /// <param name="runtimeID">
    /// The packed runtime identity allocated by this instance.
    /// </param>
    /// <returns>
    /// The live compatible object, or <see langword="null"/> when no matching object exists.
    /// </returns>
    public TIdentity? Get<TIdentity>(int runtimeID)
        where TIdentity : IdentityObject
            => m_registry.Get<TIdentity>(runtimeID);

    /// <summary>
    /// Resolves a domain-qualified runtime identity without allowing cross-session aliasing.
    /// </summary>
    /// <typeparam name="TIdentity">
    /// The required identity object contract.
    /// </typeparam>
    /// <param name="identity">
    /// The transient identity containing both its owner domain and runtime identifier.
    /// </param>
    /// <returns>
    /// The live compatible object, or <see langword="null"/> when the domain, generation, or type does not match.
    /// </returns>
    public TIdentity? Get<TIdentity>(RuntimeIdentity identity)
        where TIdentity : IdentityObject
            => identity.domainID == domainID
               ? m_registry.Get<TIdentity>(identity.runtimeID)
               : null;

    /// <summary>
    /// Resolves a registered object by its persistent identity.
    /// </summary>
    /// <typeparam name="TIdentity">
    /// The required identity object contract.
    /// </typeparam>
    /// <param name="persistentID">
    /// The non-empty persistent identity to resolve.
    /// </param>
    /// <returns>
    /// The live compatible object, or <see langword="null"/> when no matching object exists.
    /// </returns>
    public TIdentity? Get<TIdentity>(Guid persistentID)
        where TIdentity : IdentityObject
            => m_registry.Get<TIdentity>(persistentID);

    /// <summary>
    /// Revokes all runtime handles and releases observers without emitting per-object removal events.
    /// Persistent identities remain available for registration in another session.
    /// </summary>
    public void Dispose()
    {
        lock (m_observerSync)
        {
            m_registry.Retire();
            m_objectUnregistered.Clear();
        }
    }

    private sealed class BindingKey;
}
