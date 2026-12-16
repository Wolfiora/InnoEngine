using System;
using Inno.Runtime.Contracts;

namespace Inno.Runtime;

/// <summary>
/// Supplies a fresh built-in session module for each activation. The declaration stays on the module type.
/// External modules are discovered from the active script catalog.
/// </summary>
public sealed class RuntimeModuleFactory
{
    private RuntimeModuleFactory(
        Type implementation,
        Func<RuntimeModule> create
    ) {
        this.implementation = implementation;
        this.create = create;
    }

    /// <summary>
    /// Registers a built-in module without acquiring its resources during composition.
    /// </summary>
    /// <typeparam name="T">
    /// The concrete annotated module with a public parameterless constructor.
    /// </typeparam>
    /// <returns>
    /// A stateless factory for the selected composition.
    /// </returns>
    public static RuntimeModuleFactory For<T>()
        where T : RuntimeModule, new() => new(typeof(T), static () => new T());

    internal Type implementation { get; }

    internal Func<RuntimeModule> create { get; }
}
