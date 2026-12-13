using System;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scripting;

/// <summary>
/// Supplies the current project's authoring connection to host-owned editor modules.
/// </summary>
public interface IEditorAuthoring
{
    /// <summary>
    /// Gets the borrowed connection for the lifetime of the scripting module.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The scripting module has begun retirement.
    /// </exception>
    ScriptAuthoringSession authoring { get; }
}
