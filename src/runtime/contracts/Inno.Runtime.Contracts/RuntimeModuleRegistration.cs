using System;
using System.Linq;
using System.Reflection;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Binds one module declaration to the construction inputs selected by its product or type catalog.
/// The pipeline invokes the constructor once per admitted owner and owns the returned instance.
/// </summary>
public sealed class RuntimeModuleRegistration
{
    private readonly Func<RuntimeContext, RuntimeModule> m_construct;

    /// <summary>
    /// Freezes the declaration of an explicitly composed module and defers resource allocation until admission.
    /// </summary>
    /// <param name="declaration">
    /// The module identity and lifecycle policy.
    /// </param>
    /// <param name="construct">
    /// Creates an independently owned instance on the owner thread.
    /// </param>
    public RuntimeModuleRegistration(
        RuntimeModuleAttribute declaration,
        Func<RuntimeContext, RuntimeModule> construct
    ) {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(construct);
        this.descriptor = new RuntimeModuleDescriptor(
            new RuntimeModuleID(declaration.id),
            declaration.order,
            declaration.dependencies.Select(static id => new RuntimeModuleID(id)).ToArray(),
            declaration.lifetime,
            declaration.requirement
        );
        this.requiresRestart = declaration.requiresRestart;
        m_construct = construct;
    }

    /// <summary>
    /// Gets the immutable startup contract used by the dependency graph.
    /// </summary>
    public RuntimeModuleDescriptor descriptor { get; }

    /// <summary>
    /// Gets whether an active instance requires a restart before replacement or removal.
    /// </summary>
    public bool requiresRestart { get; }

    /// <summary>
    /// Gets the implementation whose constructor was bound by the product.
    /// </summary>
    public Type? implementation { get; init; }

    /// <summary>
    /// Creates an unattached instance after its dependencies become available.
    /// </summary>
    /// <param name="context">
    /// The owner and its construction resource scope.
    /// </param>
    /// <returns>
    /// The instance whose activation and retirement belong to the caller.
    /// </returns>
    public RuntimeModule Instantiate(RuntimeContext context) => m_construct(context);

    /// <summary>
    /// Registers a fresh instance factory for a built-in implementation.
    /// </summary>
    /// <typeparam name="T">
    /// The attributed module type.
    /// </typeparam>
    /// <param name="factory">
    /// Creates a new, unstarted module.
    /// </param>
    /// <returns>
    /// The engine-owned registration.
    /// </returns>
    public static RuntimeModuleRegistration Create<T>(Func<T> factory)
        where T : RuntimeModule, new()
    {
        ArgumentNullException.ThrowIfNull(factory);
        return For<T>(_ => factory());
    }

    /// <summary>
    /// Binds an attributed implementation to the strongly typed constructor selected by its product.
    /// </summary>
    /// <typeparam name="T">
    /// The concrete module bearing the lifecycle declaration.
    /// </typeparam>
    /// <param name="construct">
    /// Constructs the implementation using the selected backend or owned inputs.
    /// </param>
    /// <returns>
    /// A binding with the same declaration used by type-catalog discovery.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The implementation has no module declaration.
    /// </exception>
    public static RuntimeModuleRegistration For<T>(Func<RuntimeContext, T> construct)
        where T : RuntimeModule
    {
        ArgumentNullException.ThrowIfNull(construct);
        RuntimeModuleAttribute declaration = typeof(T).GetCustomAttribute<RuntimeModuleAttribute>(inherit: false)
                                             ?? throw new InvalidOperationException($"Module '{typeof(T)}' has no declaration.");
        return new RuntimeModuleRegistration(declaration, construct) { implementation = typeof(T) };
    }
}
