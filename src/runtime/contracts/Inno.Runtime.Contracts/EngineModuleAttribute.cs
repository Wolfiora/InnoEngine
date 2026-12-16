using System;

namespace Inno.Runtime.Contracts;

/// <summary>
/// Declares the stable identity and dependencies of a runtime module class.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public abstract class EngineModuleAttribute : Attribute
{
    /// <summary>
    /// Validates the identifier for a host or session module declaration.
    /// </summary>
    /// <param name="id">
    /// The stable identifier within the module's owner.
    /// </param>
    private protected EngineModuleAttribute(string id)
    {
        this.id = new RuntimeModuleID(id).value;
    }

    /// <summary>
    /// Gets the module ID used by dependencies and diagnostics.
    /// </summary>
    public string id { get; }

    /// <summary>
    /// Gets or sets the backend contract that selects this module for an owner.
    /// Host modules without this selector run independently of device bindings and receive no devices.
    /// Session modules without this selector run in every session.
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
