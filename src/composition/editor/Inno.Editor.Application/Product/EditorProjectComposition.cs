using Inno.Core.Execution;
using Inno.Editor.Core;
using Inno.Editor.Project;
using Inno.Runtime;
using Inno.Scripting.Reload;

namespace Inno.Editor.Application;

/// <summary>
/// Supplies the opened project and host owners to product services composed before any runtime session exists.
/// </summary>
public sealed class EditorProjectComposition
{
    /// <summary>
    /// Gets the borrowed engine host.
    /// </summary>
    public required EngineHost engine { get; init; }

    /// <summary>
    /// Gets the borrowed opened project.
    /// </summary>
    public required EditorProject project { get; init; }

    /// <summary>
    /// Gets the host reload coordinator that product services register with.
    /// </summary>
    public required EditorReloadCoordinator reloads { get; init; }

    /// <summary>
    /// Gets the borrowed process supervisor when the product supplies a private execution entry.
    /// </summary>
    public ScriptExecutionSupervisor? execution { get; init; }

    /// <summary>
    /// Gets the project budget to pass to a custom Authoring session so both script roles share replacement capacity.
    /// </summary>
    public required ScriptWorkerBudget workerBudget { get; init; }

    /// <summary>
    /// Gets the host lifetime that owns product resources; they retire after the Editor modules and sessions, in reverse order.
    /// </summary>
    public required LifetimeScope resources { get; init; }
}
