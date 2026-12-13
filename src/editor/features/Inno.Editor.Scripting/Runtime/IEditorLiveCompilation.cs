using System;
using Inno.Scripting.Compiler;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting;

/// <summary>
/// Routes compiler completions to a running world at the Editor's safe frame boundary.
/// </summary>
public interface IEditorLiveCompilation : IEditorScriptCompilation
{
    /// <summary>
    /// Gets the last published authoring compilation available to new previews, including after a rejected edit.
    /// Returns null during activation or a host fault.
    /// </summary>
    ScriptCompilationResult? authoringCompilation { get; }

    /// <summary>
    /// Binds the active world for the duration of Play.
    /// </summary>
    /// <param name="session">
    /// The published world borrowed until the returned registration is released.
    /// </param>
    /// <returns>
    /// An owner-thread registration to release before retiring the world.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The supplied session is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The module is inactive, the world has no published generation or another binding is active.
    /// </exception>
    /// <remarks>
    /// The module releases any remaining binding when it stops. Releasing an old registration again
    /// cannot detach a later binding of the same world.
    /// </remarks>
    IDisposable BindExecution(ScriptExecutionSession session);
}
