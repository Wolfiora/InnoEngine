using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Extensibility.Types;

/// <summary>
/// Copies the exact candidate ownership of a failed extension without retaining managed types or exceptions.
/// </summary>
public sealed class TypeActivationFailure
{
    internal TypeActivationFailure(
        long catalogVersion,
        string? moduleName,
        int moduleGeneration,
        string assemblyName,
        Guid typeID,
        string typeName,
        string operation,
        IEnumerable<Guid> affectedTypes
    ) {
        this.catalogVersion = catalogVersion;
        this.moduleName = moduleName;
        this.moduleGeneration = moduleGeneration;
        this.assemblyName = assemblyName;
        this.typeID = typeID;
        this.typeName = typeName;
        this.operation = operation;
        this.affectedTypes = Array.AsReadOnly(affectedTypes.Distinct().OrderBy(static id => id).ToArray());
    }

    /// <summary>
    /// Gets the candidate type-catalog version; it need not have activated successfully.
    /// </summary>
    public long catalogVersion { get; }

    /// <summary>
    /// Gets the owning module identity, or null for an engine bootstrap contribution.
    /// </summary>
    public string? moduleName { get; }

    /// <summary>
    /// Gets the module's attempted generation, or zero for an engine bootstrap contribution.
    /// </summary>
    public int moduleGeneration { get; }

    /// <summary>
    /// Gets the assembly's copied simple name.
    /// </summary>
    public string assemblyName { get; }

    /// <summary>
    /// Gets the stable identity of the extension that failed.
    /// </summary>
    public Guid typeID { get; }

    /// <summary>
    /// Gets the extension's copied managed name.
    /// </summary>
    public string typeName { get; }

    /// <summary>
    /// Gets the operation that could not complete.
    /// </summary>
    public string operation { get; }

    /// <summary>
    /// Gets stable types supplied by that same candidate module, without attributing unrelated modules.
    /// </summary>
    public IReadOnlyList<Guid> affectedTypes { get; }
}
