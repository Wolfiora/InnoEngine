using System;
using Inno.Core.Execution;

namespace Inno.Animation;

/// <summary>
/// Binds one animation service to the current asynchronous execution context.
/// </summary>
public static class AnimationExecutionContext
{
    /// <summary>
    /// Gets the animation service bound to the current execution context.
    /// </summary>
    public static IAnimationService current => ExecutionBindingManager.instance.Resolve<BindingKey, IAnimationService>();

    /// <summary>
    /// Binds one animation service until the returned strict scope is disposed.
    /// </summary>
    /// <param name="animation">
    /// Session-owned animation service.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out execution scope.
    /// </returns>
    public static IDisposable EnterScope(IAnimationService animation)
    {
        ArgumentNullException.ThrowIfNull(animation);
        return ExecutionBindingManager.instance.Enter<BindingKey, IAnimationService>(animation);
    }

    private sealed class BindingKey;
}
