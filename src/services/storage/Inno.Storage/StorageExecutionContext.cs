using System;
using Inno.Core.Execution;

namespace Inno.Storage;

/// <summary>
/// Binds application storage to the current asynchronous execution context.
/// </summary>
public static class StorageExecutionContext
{
    /// <summary>
    /// Gets the storage service bound to the current execution context.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no storage scope is active.
    /// </exception>
    public static IApplicationStorage current => ExecutionBindingManager.instance.Resolve<BindingKey, IApplicationStorage>();

    /// <summary>
    /// Binds a storage service until the returned strict last-in-first-out scope is disposed.
    /// </summary>
    /// <param name="storage">
    /// The host-owned application storage service.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out execution scope.
    /// </returns>
    public static IDisposable EnterScope(IApplicationStorage storage)
    {
        ArgumentNullException.ThrowIfNull(storage);
        return ExecutionBindingManager.instance.Enter<BindingKey, IApplicationStorage>(storage);
    }

    private sealed class BindingKey;
}
