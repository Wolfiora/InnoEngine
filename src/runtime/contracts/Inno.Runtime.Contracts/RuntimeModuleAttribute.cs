using System;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Registers a <see cref="RuntimeModule"/> for each runtime session.
/// </summary>
/// <param name="id">
/// The stable identifier used for ordering and dependencies within this owner.
/// </param>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class RuntimeModuleAttribute(string id) : Attribute
{
    /// <summary>
    /// Gets the session module ID used by dependencies and diagnostics.
    /// </summary>
    public string id { get; } = new RuntimeModuleID(id).value;

    /// <summary>
    /// Gets or sets module IDs that must attach before this instance.
    /// </summary>
    public string[] dependencies { get; set; } = [];

    /// <summary>
    /// Gets or sets the execution priority among independent modules.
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
