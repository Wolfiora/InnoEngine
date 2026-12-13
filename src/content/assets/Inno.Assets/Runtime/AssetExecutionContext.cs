using System;
using Inno.Core.Execution;

namespace Inno.Assets;

/// <summary>
/// Binds one host-owned asset lookup to the current asynchronous script execution context.
/// </summary>
/// <remarks>
/// This type is a composition boundary for Editor and Player hosts. Game code should use
/// <see cref="Assets"/> instead of managing execution scopes directly.
/// </remarks>
public static class AssetExecutionContext
{
    /// <summary>
    /// Gets the asset lookup bound to the current asynchronous execution context.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no asset lookup is active for the caller.
    /// </exception>
    public static IAssetLookup current => ExecutionBindingManager.instance.Resolve<BindingKey, IAssetLookup>();

    /// <summary>
    /// Binds an asset lookup until the returned strict last-in-first-out scope is disposed.
    /// </summary>
    /// <param name="assets">
    /// The host-owned lookup to expose to script-facing asset operations.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out execution scope owned by the caller.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="assets"/> is <see langword="null"/>.
    /// </exception>
    public static IDisposable EnterScope(IAssetLookup assets)
    {
        ArgumentNullException.ThrowIfNull(assets);
        return ExecutionBindingManager.instance.Enter<BindingKey, IAssetLookup>(assets);
    }

    private sealed class BindingKey;
}
