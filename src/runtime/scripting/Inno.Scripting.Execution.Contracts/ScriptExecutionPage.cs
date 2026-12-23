namespace Inno.Scripting.Execution;

/// <summary>
/// Identifies a bounded, on-demand inspection of a worker world.
/// </summary>
public enum ScriptExecutionPage : byte
{
    /// <summary>
    /// Retained document elements and their current layout.
    /// </summary>
    UIElements,
    /// <summary>
    /// Modules registered in the addressed world.
    /// </summary>
    Modules,
    /// <summary>
    /// The input snapshot and evaluated actions from the same simulation tick.
    /// </summary>
    InputMonitor
}
