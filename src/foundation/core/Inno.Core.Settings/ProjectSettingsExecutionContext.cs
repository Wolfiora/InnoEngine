using System;
using Inno.Core.Execution;

namespace Inno.Core.Settings;

/// <summary>
/// Binds one host-owned settings lookup to the current asynchronous script execution context.
/// </summary>
/// <remarks>
/// This type is a composition boundary for Editor and Player hosts. Game code should use
/// <see cref="Settings"/> instead of managing execution scopes directly.
/// </remarks>
public static class ProjectSettingsExecutionContext
{
    /// <summary>
    /// Gets the settings lookup bound to the current asynchronous execution context.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when no settings lookup is active for the caller.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The bound project has closed.
    /// </exception>
    public static IProjectSettingsLookup current
    {
        get
        {
            IProjectSettingsLookup settings = ExecutionBindingManager.instance.Resolve<BindingKey, IProjectSettingsLookup>();
            if (settings is ProjectSettingsStore { isInitialized: false })
            {
                throw new ObjectDisposedException(nameof(ProjectSettingsStore));
            }
            return settings;
        }
    }

    /// <summary>
    /// Binds a settings lookup until the returned strict last-in-first-out scope is disposed.
    /// </summary>
    /// <param name="settings">
    /// The host-owned settings lookup to expose to script-facing operations.
    /// </param>
    /// <returns>
    /// A strict last-in-first-out execution scope owned by the caller.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="settings"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The supplied project has closed.
    /// </exception>
    public static IDisposable EnterScope(IProjectSettingsLookup settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ObjectDisposedException.ThrowIf(settings is ProjectSettingsStore { isInitialized: false }, settings);
        return ExecutionBindingManager.instance.Enter<BindingKey, IProjectSettingsLookup>(settings);
    }

    private sealed class BindingKey;
}
