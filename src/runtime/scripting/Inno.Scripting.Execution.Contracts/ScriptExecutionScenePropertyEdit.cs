namespace Inno.Scripting.Execution;

/// <summary>
/// A property replacement bound to its exact owner in the addressed generation.
/// </summary>
/// <param name="target">
/// The transient owner verified by the worker.
/// </param>
/// <param name="change">
/// The property declaration and detached before and after values.
/// </param>
public readonly record struct ScriptExecutionScenePropertyEdit(
    ScriptExecutionSceneTarget target,
    ScriptExecutionPropertyChange change
);
