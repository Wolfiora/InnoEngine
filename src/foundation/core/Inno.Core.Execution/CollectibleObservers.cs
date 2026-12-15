using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Threading;

namespace Inno.Core.Execution;

/// <summary>
/// Owns an event invocation list and detaches plugin callbacks when their context starts unloading.
/// </summary>
/// <typeparam name="T">
/// The event delegate type.
/// </typeparam>
public sealed class CollectibleObservers<T>
    where T : Delegate
{
    private static readonly ConditionalWeakTable<AssemblyLoadContext, Watch> WATCHES = new();
    private readonly object m_gate = new();
    private T? m_handlers;

    /// <summary>
    /// Gets the current immutable multicast delegate for invocation outside the lock.
    /// </summary>
    public T? snapshot => Volatile.Read(ref m_handlers);

    /// <summary>
    /// Appends callbacks in invocation order, preserving duplicates.
    /// </summary>
    /// <param name="handler">
    /// Callbacks to register.
    /// </param>
    public void Add(T? handler)
    {
        if (handler is null) return;
        lock (m_gate)
        {
            foreach (Delegate item in handler.GetInvocationList())
            {
                if (Observe(item.Method.Module.Assembly) && Observe(item.Target?.GetType().Assembly))
                {
                    m_handlers = (T?)Delegate.Combine(m_handlers, item);
                }
            }
        }
    }

    /// <summary>
    /// Removes the last matching sequence of callbacks.
    /// </summary>
    /// <param name="handler">
    /// Callbacks to detach.
    /// </param>
    public void Remove(T? handler)
    {
        lock (m_gate)
        {
            m_handlers = (T?)Delegate.Remove(m_handlers, handler);
        }
    }

    /// <summary>
    /// Releases all callbacks.
    /// </summary>
    public void Clear()
    {
        lock (m_gate)
        {
            m_handlers = null;
        }
    }

    private bool Observe(Assembly? assembly)
    {
        if (assembly?.IsCollectible != true || AssemblyLoadContext.GetLoadContext(assembly) is not { IsCollectible: true } context)
        {
            return true;
        }
        lock (WATCHES)
        {
            return WATCHES.GetValue(context, static owner => new Watch(owner)).Register(this);
        }
    }

    private void Detach(AssemblyLoadContext owner)
    {
        lock (m_gate)
        {
            foreach (Delegate item in m_handlers?.GetInvocationList() ?? [])
            {
                if (AssemblyLoadContext.GetLoadContext(item.Method.Module.Assembly) == owner
                    || item.Target is { } target && AssemblyLoadContext.GetLoadContext(target.GetType().Assembly) == owner
                ) {
                    m_handlers = (T?)Delegate.Remove(m_handlers, item);
                }
            }
        }
    }

    private sealed class Watch
    {
        private readonly List<WeakReference<CollectibleObservers<T>>> m_lists = [];
        private bool m_retired;

        internal Watch(AssemblyLoadContext owner)
        {
            owner.Unloading += Retire;
        }

        internal bool Register(CollectibleObservers<T> observers)
        {
            if (m_retired) return false;
            m_lists.RemoveAll(static weak => !weak.TryGetTarget(out _));
            if (!m_lists.Exists(weak => weak.TryGetTarget(out var current) && current == observers))
            {
                m_lists.Add(new WeakReference<CollectibleObservers<T>>(observers));
            }
            return true;
        }

        private void Retire(AssemblyLoadContext owner)
        {
            lock (WATCHES)
            {
                m_retired = true;
            }
            foreach (var weak in m_lists)
            {
                if (weak.TryGetTarget(out var list)) list.Detach(owner);
            }
            m_lists.Clear();
        }
    }
}
