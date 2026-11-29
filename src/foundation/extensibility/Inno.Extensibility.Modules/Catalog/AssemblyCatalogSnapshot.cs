using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;

namespace Inno.Extensibility.Modules;

/// <summary>
/// Represents an immutable view of the assemblies participating in one catalog generation.
/// </summary>
/// <remarks>
/// A snapshot retains its assemblies. Consumers must not keep obsolete snapshots after a reload,
/// because doing so can delay unloading a collectible assembly context.
/// </remarks>
public sealed class AssemblyCatalogSnapshot
{
    private readonly IReadOnlyList<Assembly> m_assemblies;
    private readonly IReadOnlyDictionary<Assembly, AssemblyModuleInfo> m_modules;

    internal AssemblyCatalogSnapshot(
        long version,
        Assembly[] assemblies,
        IReadOnlyDictionary<Assembly, AssemblyModuleInfo> modules
    ) {
        this.version = version;
        m_assemblies = Array.AsReadOnly((Assembly[])assemblies.Clone());
        m_modules = new ReadOnlyDictionary<Assembly, AssemblyModuleInfo>(new Dictionary<Assembly, AssemblyModuleInfo>(modules));
    }

    /// <summary>
    /// Gets the monotonically increasing catalog version.
    /// </summary>
    public long version { get; }

    /// <summary>
    /// Gets the host and active module assemblies in this generation.
    /// </summary>
    public IReadOnlyList<Assembly> assemblies => m_assemblies;

    /// <summary>
    /// Reads the declared module owner of an exact assembly in this candidate or active catalog.
    /// </summary>
    /// <param name="assembly">
    /// The assembly whose ownership must match this snapshot.
    /// </param>
    /// <param name="module">
    /// Receives copied module metadata without retaining assembly objects, or null for host bootstrap assemblies.
    /// </param>
    /// <returns>
    /// Whether the assembly belongs to a declared module.
    /// </returns>
    /// <remarks>
    /// The generation can still be a candidate. Reading its origin does not establish successful activation.
    /// </remarks>
    public bool TryGetModule(
        Assembly assembly,
        out AssemblyModuleInfo? module
    ) {
        ArgumentNullException.ThrowIfNull(assembly);
        return m_modules.TryGetValue(assembly, out module);
    }
}
