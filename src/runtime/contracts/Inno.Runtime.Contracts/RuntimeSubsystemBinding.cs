using System;
using System.Linq;
using System.Reflection;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Binds one subsystem declaration to the construction inputs selected by its product or type catalog.
/// The pipeline invokes the constructor once per admitted owner and owns the returned instance.
/// Derive only for typed construction policies that preserve the declared owner lifetime.
/// </summary>
public class RuntimeSubsystemBinding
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
    public Type? implementation { get; private protected init; }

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
}

/// <summary>
/// Binds an attributed implementation to the strongly typed constructor selected by its product.
/// </summary>
/// <typeparam name="T">
/// The concrete subsystem bearing the lifecycle declaration.
/// </typeparam>
public sealed class RuntimeSubsystemBinding<T> : RuntimeSubsystemBinding
    where T : RuntimeSubsystem
{
    /// <summary>
    /// Creates a deferred binding using the same declaration as type-catalog discovery.
    /// </summary>
    /// <param name="construct">
    /// Constructs the implementation using the selected backend or owned inputs.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The implementation has no subsystem declaration.
    /// </exception>
    public RuntimeSubsystemBinding(Func<RuntimeSubsystemContext, T> construct)
        : base(
            typeof(T).GetCustomAttribute<RuntimeSubsystemAttribute>(inherit: false)
            ?? throw new InvalidOperationException($"Subsystem '{typeof(T)}' has no declaration."),
            construct
        )
    {
        this.implementation = typeof(T);
    }
}
