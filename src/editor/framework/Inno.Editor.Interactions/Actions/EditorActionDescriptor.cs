using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one action contribution using neutral metadata safe to retain after plugin retirement.
/// </summary>
public sealed class EditorActionDescriptor
{
    internal EditorActionDescriptor(
        Guid generation,
        string action,
        string area,
        int priority,
        string implementation,
        string source,
        string targetContract,
        string argumentContract
    ) {
        this.generation = generation;
        this.action = action;
        this.area = area;
        this.priority = priority;
        this.implementation = implementation;
        this.source = source;
        this.targetContract = targetContract;
        this.argumentContract = argumentContract;
    }

    /// <summary>
    /// Gets the immutable contribution generation to use as a request precondition.
    /// </summary>
    public Guid generation { get; }

    /// <summary>
    /// Gets the stable action identifier shared by intentionally dispatched contributions.
    /// </summary>
    public string action { get; }

    /// <summary>
    /// Gets the exact routing area, or empty when every area is accepted.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the declared priority after area and target specificity.
    /// </summary>
    public int priority { get; }

    /// <summary>
    /// Gets the contributing declaration's display name without retaining its type.
    /// </summary>
    public string implementation { get; }

    /// <summary>
    /// Gets the contributing assembly's name without retaining the assembly.
    /// </summary>
    public string source { get; }

    /// <summary>
    /// Gets the declared target contract, or empty for targetless dispatch.
    /// </summary>
    public string targetContract { get; }

    /// <summary>
    /// Gets the declared argument contract, or empty for no argument.
    /// </summary>
    public string argumentContract { get; }
}
