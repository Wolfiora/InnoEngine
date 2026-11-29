using System;
using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one declared query in the active catalog generation.
/// </summary>
public sealed class EditorQueryDescriptor
{
    internal EditorQueryDescriptor(
        Guid generation,
        string query,
        string implementation,
        string source,
        string argumentContract,
        IReadOnlyList<EditorActionValueContract> parameterContracts,
        string resultContract,
        string description
    ) {
        this.generation = generation;
        this.query = query;
        this.implementation = implementation;
        this.source = source;
        this.argumentContract = argumentContract;
        this.parameterContracts = parameterContracts;
        this.resultContract = resultContract;
        this.description = description;
    }

    /// <summary>
    /// Gets the catalog generation that published this declaration.
    /// </summary>
    public Guid generation { get; }

    /// <summary>
    /// Gets the stable query identifier.
    /// </summary>
    public string query { get; }

    /// <summary>
    /// Gets the implementing type name.
    /// </summary>
    public string implementation { get; }

    /// <summary>
    /// Gets the declaring assembly name, identifying the engine feature or plugin owner.
    /// </summary>
    public string source { get; }

    /// <summary>
    /// Gets the argument contract, or an empty string when the query takes no argument.
    /// </summary>
    public string argumentContract { get; }

    /// <summary>
    /// Gets the value contracts reachable from the argument.
    /// </summary>
    public IReadOnlyList<EditorActionValueContract> parameterContracts { get; }

    /// <summary>
    /// Gets the result snapshot contract.
    /// </summary>
    public string resultContract { get; }

    /// <summary>
    /// Gets the declared one-sentence purpose, or an empty string when the declaration provides none.
    /// </summary>
    public string description { get; }
}
