using System;
using System.Linq;
using System.Reflection;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Binds one subsystem declaration to the construction inputs selected by its product or type catalog.
/// The pipeline invokes the constructor once per admitted owner and owns the returned instance.
/// </summary>
public sealed class RuntimeSubsystemBinding
{
    private readonly Func<RuntimeSubsystemContext, RuntimeSubsystem> m_construct;

    /// <summary>
    /// Freezes the declaration of an explicitly composed subsystem and defers resource allocation until admission.
    /// </summary>
    /// <param name="declaration">
    /// The subsystem identity and lifecycle policy.
    /// </param>
    /// <param name="construct">
    /// Creates an independently owned instance on the owner thread.
    /// </param>
    public RuntimeSubsystemBinding(
        RuntimeSubsystemAttribute declaration,
        Func<RuntimeSubsystemContext, RuntimeSubsystem> construct
    ) {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(construct);
        this.descriptor = new RuntimeSubsystemDescriptor(
            new RuntimeSubsystemID(declaration.id),
            declaration.order,
            declaration.dependencies.Select(static id => new RuntimeSubsystemID(id)).ToArray(),
            declaration.lifetime,
            declaration.requirement
        );
        this.requiresRestart = declaration.requiresRestart;
        m_construct = construct;
    }

    /// <summary>
    /// Gets the immutable startup contract used by the dependency graph.
    /// </summary>
    public RuntimeSubsystemDescriptor descriptor { get; }

    /// <summary>
    /// Gets whether an active instance requires a restart before replacement or removal.
    /// </summary>
    public bool requiresRestart { get; }

    /// <summary>
    /// Gets the implementation whose constructor was bound by the product.
    /// </summary>
    public Type? implementation { get; private init; }

    /// <summary>
    /// Creates an unattached instance after its dependencies become available.
    /// </summary>
    /// <param name="context">
    /// The owner and its construction resource scope.
    /// </param>
    /// <returns>
    /// The instance whose activation and retirement belong to the caller.
    /// </returns>
    public RuntimeSubsystem Create(RuntimeSubsystemContext context) => m_construct(context);

    /// <summary>
    /// Binds an attributed implementation to the strongly typed constructor selected by its product.
    /// </summary>
    /// <typeparam name="T">
    /// The concrete subsystem bearing the lifecycle declaration.
    /// </typeparam>
    /// <param name="construct">
    /// Constructs the implementation using the selected backend or owned inputs.
    /// </param>
    /// <returns>
    /// A binding with the same declaration used by type-catalog discovery.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The implementation has no subsystem declaration.
    /// </exception>
    public static RuntimeSubsystemBinding For<T>(Func<RuntimeSubsystemContext, T> construct)
        where T : RuntimeSubsystem
    {
        ArgumentNullException.ThrowIfNull(construct);
        RuntimeSubsystemAttribute declaration = typeof(T).GetCustomAttribute<RuntimeSubsystemAttribute>(inherit: false)
                                                ?? throw new InvalidOperationException($"Subsystem '{typeof(T)}' has no declaration.");
        return new RuntimeSubsystemBinding(declaration, construct) { implementation = typeof(T) };
    }
}
