using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;

namespace Inno.Core.Execution;

/// <summary>
/// Owns the process lifetime registry of revocable execution slots for script-facing services.
/// </summary>
/// <remarks>
/// <lifetime scope="process" tests="Inno.Core.Execution.Tests.ExecutionBindingManagerTests"/>
/// A service uses its own private key type. The weak keys allow collectible service assemblies
/// to unload. Only live execution scopes hold the bound values, including during nested calls.
/// </remarks>
public sealed class ExecutionBindingManager
{
    private readonly ConditionalWeakTable<Type, object> m_slots = new();
    private readonly ExecutionSlot<CancellationToken> m_session = new("session lifetime");

    private ExecutionBindingManager()
    {
        if (AssemblyLoadContext.GetLoadContext(typeof(ExecutionBindingManager).Assembly) != AssemblyLoadContext.Default)
        {
            throw new InvalidOperationException("Execution bindings must use the shared Core Execution assembly.");
        }
    }

    /// <summary>
    /// Gets the unique process owner shared by all hosts.
    /// </summary>
    public static ExecutionBindingManager instance { get; } = new();

    /// <summary>
    /// Marks subsequent bindings as belonging to one session until the caller exits this scope.
    /// </summary>
    /// <param name="cancellationToken">
    /// A unique token cancelled when the session retires, including while callers still hold scopes.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out scope that restores the previous session.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The session supplied a token that cannot be cancelled.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The session has already retired.
    /// </exception>
    public IDisposable EnterSession(CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            throw new ArgumentException("Session bindings must be revocable.", nameof(cancellationToken));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return m_session.Enter(cancellationToken);
    }

    /// <summary>
    /// Binds a service for the current operation, inheriting any session lifetime.
    /// </summary>
    /// <typeparam name="TKey">
    /// The private key type of the declaring service.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The service contract associated with this key.
    /// </typeparam>
    /// <param name="value">
    /// The borrowed value exposed for this operation.
    /// </param>
    /// <param name="threadAffine">
    /// Whether access and retirement require the entering thread.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out scope that clears inherited references upon disposal.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The value is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A different service contract has already claimed this key.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The active session has retired.
    /// </exception>
    public IDisposable Enter<TKey, TValue>(
        TValue value,
        bool threadAffine = false
    ) {
        ArgumentNullException.ThrowIfNull(value);
        m_session.TryGet(out CancellationToken session);
        ObjectDisposedException.ThrowIf(session.IsCancellationRequested, typeof(TValue));
        return Slot<TKey, TValue>().Enter((value, session), threadAffine);
    }

    /// <summary>
    /// Resolves a live service without falling through a revoked or mismatched child scope.
    /// </summary>
    /// <typeparam name="TKey">
    /// The private key type of the declaring service.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The service contract associated with this key.
    /// </typeparam>
    /// <returns>
    /// The active borrowed value.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The service is unavailable, mismatched or inaccessible on this thread.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The owning session has retired.
    /// </exception>
    public TValue Resolve<TKey, TValue>()
    {
        (TValue value, CancellationToken session) = Slot<TKey, TValue>().current;
        ObjectDisposedException.ThrowIf(session.IsCancellationRequested, typeof(TValue));
        if (!Matches(session))
        {
            throw new InvalidOperationException($"The active session does not own the '{typeof(TValue).Name}' binding.");
        }
        return value;
    }

    /// <summary>
    /// Tries to resolve a live service on this thread within the owning session.
    /// </summary>
    /// <typeparam name="TKey">
    /// The private key type of the declaring service.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The service contract associated with this key.
    /// </typeparam>
    /// <param name="value">
    /// The borrowed value when available, otherwise its default value.
    /// </param>
    /// <returns>
    /// Whether this caller may access the binding.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A different service contract has already claimed this key.
    /// </exception>
    public bool TryGet<TKey, TValue>([MaybeNullWhen(false)] out TValue value)
    {
        if (Slot<TKey, TValue>().TryGet(out var binding)
            && !binding.session.IsCancellationRequested && Matches(binding.session)
        ) {
            value = binding.value;
            return true;
        }
        value = default;
        return false;
    }

    /// <summary>
    /// Masks a service during an operation that cannot admit calls to it.
    /// </summary>
    /// <typeparam name="TKey">
    /// The private key type of the declaring service.
    /// </typeparam>
    /// <typeparam name="TValue">
    /// The service contract associated with this key.
    /// </typeparam>
    /// <returns>
    /// A strict last-in-first-out scope that restores the previous binding.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A different service contract has already claimed this key.
    /// </exception>
    public IDisposable Suspend<TKey, TValue>() => Slot<TKey, TValue>().Suspend();

    private bool Matches(CancellationToken cancellationToken)
        => !cancellationToken.CanBeCanceled || m_session.TryGet(out CancellationToken current) && current == cancellationToken;

    private ExecutionSlot<(TValue value, CancellationToken session)> Slot<TKey, TValue>()
    {
        object slot = m_slots.GetValue(typeof(TKey), static _ => new ExecutionSlot<(TValue, CancellationToken)>(typeof(TValue).Name));
        return slot as ExecutionSlot<(TValue, CancellationToken)>
               ?? throw new InvalidOperationException($"The '{typeof(TKey).Name}' binding already has a different contract.");
    }
}
