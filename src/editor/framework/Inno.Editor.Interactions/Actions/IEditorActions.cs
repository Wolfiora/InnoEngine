using System.Collections.Generic;
using System.Threading;

namespace Inno.Editor.Interactions;

/// <summary>
/// Exposes the existing Editor action catalog and owner-thread execution independently of presentation.
/// </summary>
/// <remarks>
/// Calls run synchronously on the workspace owner thread. Communication transports enqueue neutral
/// requests for that thread; they do not invoke this service on their own worker threads.
/// </remarks>
public interface IEditorActions
{
    /// <summary>
    /// Creates an owner-thread client whose unfinished edits are canceled when it is disposed.
    /// </summary>
    /// <returns>
    /// A caller-owned client; transport owners dispose it on disconnect before releasing their workspace.
    /// </returns>
    /// <remarks>
    /// Clients share this catalog, action router and history. They do not create another command implementation.
    /// </remarks>
    EditorActionClient CreateClient();

    /// <summary>
    /// Captures current contribution descriptions without retaining any extension instance.
    /// </summary>
    /// <param name="action">
    /// An exact action identifier, or null to list the complete catalog.
    /// </param>
    /// <returns>
    /// Immutable descriptions tagged with their current generation; intentional overloads remain distinct.
    /// </returns>
    IReadOnlyList<EditorActionDescriptor> Describe(string? action = null);

    /// <summary>
    /// Encodes a typed argument through Core Serialization using the matching declared action contract.
    /// </summary>
    /// <param name="action">
    /// The stable action identifier.
    /// </param>
    /// <param name="argument">
    /// A borrowed argument used only during this synchronous capture. Structured ISerializable arguments
    /// must have their exact declared concrete type and use registered Core property metadata.
    /// </param>
    /// <param name="targets">
    /// Explicit ordered targets, or null for a targetless request.
    /// </param>
    /// <param name="area">
    /// The explicit routing area.
    /// </param>
    /// <returns>
    /// An independently owned request constrained to the captured catalog generation.
    /// </returns>
    /// <exception cref="System.ArgumentException">
    /// The target or argument does not match one unambiguous action declaration.
    /// </exception>
    /// <exception cref="System.InvalidOperationException">
    /// The host lacks serialization, the declared value is unsupported, or the caller is not on the owner thread.
    /// </exception>
    EditorActionRequest CreateRequest(
        string action,
        object argument,
        IReadOnlyList<EditorObjectReference>? targets = null,
        string area = "editor/global"
    );

    /// <summary>
    /// Resolves and checks an explicit request without executing it or recording history.
    /// </summary>
    /// <param name="request">
    /// Neutral request whose identities and parameters are checked in this workspace.
    /// </param>
    /// <returns>
    /// Current availability and a precise rejection reason. Execution always checks again.
    /// </returns>
    EditorActionAvailability Query(EditorActionRequest request);

    /// <summary>
    /// Resolves and executes a request through the same routing used by the desktop Editor.
    /// </summary>
    /// <param name="request">
    /// Neutral request whose identities and parameters are checked in this workspace.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation checked before execution and made available to the action implementation.
    /// </param>
    /// <returns>
    /// The operation outcome, neutral diagnostic and produced identities.
    /// </returns>
    EditorActionResult Execute(
        EditorActionRequest request,
        CancellationToken cancellationToken = default
    );
}
