using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines how a host creates a built-in editor module for each generation.
/// </summary>
public sealed class EditorModuleRegistration
{
    private EditorModuleRegistration(
        Type type,
        Func<EditorModule> factory
    ) {
        this.type = type;
        this.factory = factory;
    }

    /// <summary>
    /// Registers a factory that must return a fresh module on every invocation.
    /// </summary>
    /// <typeparam name="T">
    /// The concrete attributed module type.
    /// </typeparam>
    /// <param name="factory">
    /// Creates an unstarted instance.
    /// </param>
    /// <returns>
    /// The registration for the host's module list.
    /// </returns>
    public static EditorModuleRegistration Create<T>(Func<T> factory)
        where T : EditorModule, new()
    {
        ArgumentNullException.ThrowIfNull(factory);
        return new EditorModuleRegistration(typeof(T), factory);
    }

    internal Type type { get; }
    internal Func<EditorModule> factory { get; }
}
