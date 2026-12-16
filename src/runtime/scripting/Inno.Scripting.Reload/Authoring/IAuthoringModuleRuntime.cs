using System;
using System.Collections.Generic;

namespace Inno.Scripting.Reload;

/// <summary>
/// Runs project editor modules inside the isolated authoring process for one compilation.
/// Dispose stops the generation before other authoring owners are released.
/// </summary>
public interface IAuthoringModuleRuntime : IDisposable
{
    /// <summary>
    /// Starts the generation after its assemblies are published in the worker.
    /// </summary>
    /// <returns>
    /// Detached descriptions in dependency order.
    /// </returns>
    IReadOnlyList<AuthoringModule> Start();

    /// <summary>
    /// Advances the active editor modules with timing and focus supplied by the editor.
    /// </summary>
    /// <param name="deltaTime">
    /// Elapsed editor time in seconds.
    /// </param>
    /// <param name="totalTime">
    /// The editor clock in seconds.
    /// </param>
    /// <param name="isFocused">
    /// Whether an editor viewport has focus.
    /// </param>
    void Update(
        float deltaTime,
        float totalTime,
        bool isFocused
    );
}
