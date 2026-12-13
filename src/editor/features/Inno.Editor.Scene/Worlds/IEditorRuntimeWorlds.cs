using System;
using Inno.Runtime;
using Inno.Scripting.Api;

namespace Inno.Editor.Scene;

/// <summary>
/// Publishes isolated runtime worlds, such as scene previews, to the shared scene queries.
/// </summary>
/// <remarks>
/// A registered world is readable through the same scene, object, component, system and property queries as the
/// presented scene world. Its scenes are not editable through authoring actions and never enter History or persistence.
/// Use on the Editor owner thread; dispose the registration before the session retires.
/// </remarks>
public interface IEditorRuntimeWorlds
{
    /// <summary>
    /// Makes the loaded scenes of an isolated runtime session readable through scene queries.
    /// </summary>
    /// <param name="session">
    /// A live session whose identity domain is registered with the Editor interactions.
    /// </param>
    /// <param name="refresh">
    /// Refreshes detached presentation data on the owner thread before resolving a query in this domain.
    /// </param>
    /// <returns>
    /// A registration that removes the world from scene queries when disposed.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The query module is inactive, the caller is outside its owner thread or the session is already registered.
    /// </exception>
    /// <exception cref="ObjectDisposedException">
    /// The session has retired.
    /// </exception>
    /// <remarks>
    /// Dispose on the owner thread. Stopping the module revokes every registration and releases its refresh callback.
    /// </remarks>
    [ScriptingApiIgnore]
    IDisposable Register(
        RuntimeSession session,
        Action? refresh = null
    );
}
