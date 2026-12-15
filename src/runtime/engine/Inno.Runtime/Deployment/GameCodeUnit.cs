using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Inno.Extensibility.Modules;

namespace Inno.Runtime;

/// <summary>
/// Freezes the code ownership, ordered assembly identities and dependencies of one logical code unit.
/// </summary>
public sealed class GameCodeUnit
{
    /// <summary>
    /// Copies and validates a code unit contribution without retaining mutable manifest objects.
    /// </summary>
    /// <param name="name">
    /// The stable code unit identity.
    /// </param>
    /// <param name="domain">
    /// The ownership domain of this game's code.
    /// </param>
    /// <param name="assemblies">
    /// The exact ordered code identities to activate.
    /// </param>
    /// <param name="dependencies">
    /// The logical code units that precede this contribution.
    /// </param>
    /// <exception cref="System.IO.InvalidDataException">
    /// The code unit identity, domain, code or dependencies are invalid.
    /// </exception>
    public GameCodeUnit(
        string name,
        AssemblyDomain domain,
        IReadOnlyList<GameCodeAssembly> assemblies,
        IReadOnlyList<string> dependencies
    ) {
        ArgumentNullException.ThrowIfNull(assemblies);
        ArgumentNullException.ThrowIfNull(dependencies);
        if (assemblies.Any(static assembly => assembly is null))
        {
            throw new InvalidDataException("A code unit contains a null assembly identity.");
        }
        var declaration = new GameRuntimeCodeUnit
        {
            name = name,
            domain = domain,
            assemblies = assemblies.Select(static assembly => new GameRuntimeAssembly
            {
                name = assembly.name,
                contentFingerprint = assembly.contentFingerprint
            }).ToArray(),
            dependencies = dependencies.ToArray()
        };
        declaration.Validate();
        this.name = name;
        this.domain = domain;
        this.assemblies = Array.AsReadOnly(assemblies.ToArray());
        this.dependencies = Array.AsReadOnly(dependencies.ToArray());
    }

    /// <summary>
    /// Gets the stable logical code unit identity.
    /// </summary>
    public string name { get; }

    /// <summary>
    /// Gets the ownership domain of this contribution.
    /// </summary>
    public AssemblyDomain domain { get; }

    /// <summary>
    /// Gets the exact ordered code identities.
    /// </summary>
    public IReadOnlyList<GameCodeAssembly> assemblies { get; }

    /// <summary>
    /// Gets the logical code units required before activation.
    /// </summary>
    public IReadOnlyList<string> dependencies { get; }
}
