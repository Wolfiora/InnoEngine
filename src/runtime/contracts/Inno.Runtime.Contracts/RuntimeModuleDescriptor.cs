using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Describes stable ordering and dependency requirements for one runtime module.
/// </summary>
public sealed class RuntimeModuleDescriptor
{
    /// <summary>
    /// Creates an immutable runtime module descriptor.
    /// </summary>
    /// <param name="id">
    /// The unique module protocol identifier.
    /// </param>
    /// <param name="order">
    /// The deterministic tie-break order among otherwise independent modules.
    /// </param>
    /// <param name="dependencies">
    /// Features that must attach and execute before this module.
    /// </param>
    /// <param name="lifetime">
    /// The exclusive Host or Session lifetime required by this module.
    /// </param>
    /// <param name="requirement">
    /// Whether startup must succeed or may remain explicitly unavailable after complete compensation.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="id"/> is invalid or a dependency is invalid, duplicated, or self-referential.
    /// </exception>
    public RuntimeModuleDescriptor(
        RuntimeModuleID id,
        int order = 0,
        IReadOnlyList<RuntimeModuleID>? dependencies = null,
        RuntimeModuleLifetime lifetime = RuntimeModuleLifetime.Session,
        RuntimeModuleRequirement requirement = RuntimeModuleRequirement.Required
    ) {
        if (!id.isValid)
        {
            throw new ArgumentException("A runtime module requires a valid ID.", nameof(id));
        }
        if (!Enum.IsDefined(lifetime))
        {
            throw new ArgumentOutOfRangeException(nameof(lifetime));
        }
        if (!Enum.IsDefined(requirement))
        {
            throw new ArgumentOutOfRangeException(nameof(requirement));
        }
        RuntimeModuleID[] dependencySnapshot = dependencies?.ToArray() ?? [];
        if (dependencySnapshot.Any(static dependency => !dependency.isValid))
        {
            throw new ArgumentException("Runtime module dependencies must be valid.", nameof(dependencies));
        }
        if (dependencySnapshot.Contains(id))
        {
            throw new ArgumentException("A runtime module cannot depend on itself.", nameof(dependencies));
        }
        if (dependencySnapshot.Distinct().Count() != dependencySnapshot.Length)
        {
            throw new ArgumentException("Runtime module dependencies must be unique.", nameof(dependencies));
        }
        this.id = id;
        this.order = order;
        this.dependencies = Array.AsReadOnly(dependencySnapshot);
        this.lifetime = lifetime;
        this.requirement = requirement;
    }

    /// <summary>
    /// Gets the unique module protocol identifier.
    /// </summary>
    public RuntimeModuleID id { get; }

    /// <summary>
    /// Gets the exclusive owner scope required by this module.
    /// </summary>
    public RuntimeModuleLifetime lifetime { get; }

    /// <summary>
    /// Gets the deterministic order used after dependency constraints.
    /// </summary>
    public int order { get; }

    /// <summary>
    /// Gets the immutable required-module identifiers.
    /// </summary>
    public IReadOnlyList<RuntimeModuleID> dependencies { get; }

    /// <summary>
    /// Gets whether this module must start for its owner to become available.
    /// </summary>
    public RuntimeModuleRequirement requirement { get; }
}
