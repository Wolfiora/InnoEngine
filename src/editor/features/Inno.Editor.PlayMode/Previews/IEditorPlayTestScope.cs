using System;
using System.Threading;
using Inno.Scene;

namespace Inno.Editor.PlayMode;

/// <summary>
/// Borrows one paused Preview for synchronous project-test execution.
/// </summary>
public interface IEditorPlayTestScope
{
    /// <summary>
    /// Runs a callback inside the Preview's execution, UI and audio scopes and retires the Preview afterward.
    /// </summary>
    /// <param name="source">
    /// The live Edit scene to clone.
    /// </param>
    /// <param name="seed">
    /// The deterministic seed for the Preview.
    /// </param>
    /// <param name="test">
    /// The synchronous callback; its world capability is valid only during this callback.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels startup and subsequent frame or input operations.
    /// </param>
    void Run(
        GameScene source,
        int seed,
        Action<IEditorPlayTestWorld> test,
        CancellationToken cancellationToken
    );
}
