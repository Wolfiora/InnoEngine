using System;
using System.Collections.Generic;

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
        string argumentContract,
        IReadOnlyList<EditorActionValueContract> parameterContracts,
        bool transactional,
        string description,
        bool presentationOnly
    ) {
        this.generation = generation;
        this.action = action;
        this.area = area;
        this.priority = priority;
        this.implementation = implementation;
        this.source = source;
        this.targetContract = targetContract;
        this.argumentContract = argumentContract;
        this.parameterContracts = parameterContracts;
        this.transactional = transactional;
        this.description = description;
        this.presentationOnly = presentationOnly;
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

    /// <summary>
    /// Gets the finite graph of parameter shapes rooted at argumentContract, with no plugin types or callbacks.
    /// </summary>
    /// <remarks>
    /// Empty for an action without arguments. Nested and recursive members refer to contracts by name.
    /// Opaque values explicitly report the missing structural contract; describing them does not instantiate them.
    /// </remarks>
    public IReadOnlyList<EditorActionValueContract> parameterContracts { get; }

    /// <summary>
    /// Gets whether this contribution can participate in a client-owned reversible editing operation.
    /// </summary>
    public bool transactional { get; }

    /// <summary>
    /// Gets the declared one-sentence purpose, or an empty string when the declaration provides none.
    /// </summary>
    public string description { get; }

    /// <summary>
    /// Gets whether this declaration belongs exclusively to the desktop presentation.
    /// </summary>
    public bool presentationOnly { get; }
}
