using System;
using System.Threading;
using System.Threading.Tasks;

namespace Inno.Editor.Automation;

/// <summary>
/// Owns an automation endpoint and its owner-thread frame pump for one local command invocation.
/// </summary>
public interface IEditorCliSession : IDisposable
{
    /// <summary>
    /// Gets the endpoint identity of the product opened for the command.
    /// </summary>
    EditorAutomationSession session { get; }

    /// <summary>
    /// Completes asynchronous host preparation before the CLI connects to the endpoint.
    /// </summary>
    /// <param name="cancellationToken">
    /// Cancels startup preparation before requests are admitted.
    /// </param>
    /// <returns>
    /// A task that completes after the endpoint is ready for connection.
    /// </returns>
    Task PrepareAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Advances the local endpoint while the adapter is awaiting I/O.
    /// </summary>
    /// <param name="deltaTime">
    /// The time interval supplied to the product loop, in seconds.
    /// </param>
    void Update(float deltaTime);
}
