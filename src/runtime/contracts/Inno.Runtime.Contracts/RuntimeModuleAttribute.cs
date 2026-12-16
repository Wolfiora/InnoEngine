using System;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Declares the stable identity, owner and dependencies of a runtime module class.
/// </summary>
/// <param name="id">
/// The unique module ID within the owner pipeline.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RuntimeModuleAttribute(string id) : Attribute
{
    /// <summary>
    /// Gets the module ID used by dependencies and diagnostics.
    /// </summary>
    public string id { get; } = new RuntimeModuleID(id).value;

    /// <summary>
    /// Gets or sets the host or session that owns each instance.
    /// </summary>
    public RuntimeModuleLifetime lifetime { get; set; } = RuntimeModuleLifetime.Session;

    /// <summary>
    /// Gets or sets the backend contract that selects this module for an owner.
    /// When omitted, every owner of the declared lifetime discovers the module.
    /// </summary>
    public Type? backend { get; set; }

    /// <summary>
    /// Gets or sets module IDs that must attach before this instance.
    /// </summary>
    public string[] dependencies { get; set; } = [];

    /// <summary>
    /// Gets or sets the execution priority among modules whose dependencies are ready.
    /// </summary>
    public int order { get; set; }

    /// <summary>
    /// Gets or sets how the owner handles an unavailable dependency or a failed activation.
    /// </summary>
    public RuntimeModuleRequirement requirement { get; set; } = RuntimeModuleRequirement.Required;

    /// <summary>
    /// Gets or sets whether replacement requires releasing an exclusive resource first.
    /// An active instance with this requirement must be replaced by restarting the host.
    /// </summary>
    public bool requiresRestart { get; set; }
}
