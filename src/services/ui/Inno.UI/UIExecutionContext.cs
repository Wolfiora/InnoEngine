using System;
using Inno.Core.Execution;

namespace Inno.UI;

/// <summary>
/// Binds one UI service to the current asynchronous execution context.
/// </summary>
public static class UIExecutionContext
{
    /// <summary>
    /// Gets the UI service bound to the current execution context.
    /// </summary>
    public static IUIService current => ExecutionBindingManager.instance.Resolve<BindingKey, IUIService>();

    /// <summary>
    /// Binds a UI service until the returned strict last-in-first-out scope is disposed.
    /// </summary>
    /// <param name="ui">
    /// The host-owned UI service.
    /// </param>
    /// <returns>
    /// The caller-owned binding scope.
    /// </returns>
    public static IDisposable EnterScope(IUIService ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        return ExecutionBindingManager.instance.Enter<BindingKey, IUIService>(ui);
    }

    private sealed class BindingKey;
}
