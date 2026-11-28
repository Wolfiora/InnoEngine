using System;
using System.Collections.Generic;
using Inno.Core.Diagnostics;

namespace Inno.Editor.Interactions;

/// <summary>
/// Reports an operation's outcome using immutable values that do not retain plugin objects.
/// </summary>
public sealed class EditorActionResult
{
    private EditorActionResult(
        EditorActionStatus status,
        string message,
        Diagnostic? diagnostic,
        EditorObjectReference[] objects,
        Guid operationID = default
    ) {
        this.status = status;
        this.message = message;
        this.diagnostic = diagnostic;
        this.objects = Array.AsReadOnly((EditorObjectReference[])objects.Clone());
        this.operationID = operationID;
    }

    /// <summary>
    /// Gets the operation outcome, independent of menu visibility.
    /// </summary>
    public EditorActionStatus status { get; }

    /// <summary>
    /// Gets whether the operation completed successfully.
    /// </summary>
    public bool succeeded => status == EditorActionStatus.Succeeded;

    /// <summary>
    /// Gets whether the request completed or admitted ongoing work.
    /// </summary>
    public bool accepted => status is EditorActionStatus.Succeeded or EditorActionStatus.Running;

    /// <summary>
    /// Gets the actionable explanation, or an empty string for ordinary success.
    /// </summary>
    public string message { get; }

    /// <summary>
    /// Gets the neutral diagnostic associated with a rejection or failure.
    /// </summary>
    public Diagnostic? diagnostic { get; }

    /// <summary>
    /// Gets identities produced by the operation, without borrowing the underlying objects.
    /// </summary>
    public IReadOnlyList<EditorObjectReference> objects { get; }

    /// <summary>
    /// Gets the client-owned pending edit identity, or empty for a completed action without ongoing ownership.
    /// </summary>
    public Guid operationID { get; }

    /// <summary>
    /// Reports successful completion with independently copied output references.
    /// </summary>
    /// <param name="objects">
    /// Live references created or selected by this operation.
    /// </param>
    /// <returns>
    /// An immutable completed result.
    /// </returns>
    public static EditorActionResult Success(params EditorObjectReference[] objects)
    {
        ArgumentNullException.ThrowIfNull(objects);
        return new EditorActionResult(EditorActionStatus.Succeeded, string.Empty, null, objects);
    }

    /// <summary>
    /// Reports a rejection or failure without retaining an exception or plugin instance.
    /// </summary>
    /// <param name="status">
    /// A status other than success or running.
    /// </param>
    /// <param name="message">
    /// The user-facing explanation.
    /// </param>
    /// <param name="diagnostic">
    /// Optional neutral detail shared with Diagnostics.
    /// </param>
    /// <returns>
    /// An immutable failure result.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The status describes success or the explanation is empty.
    /// </exception>
    public static EditorActionResult Failure(
        EditorActionStatus status,
        string message,
        Diagnostic? diagnostic = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (!Enum.IsDefined(status) || status is EditorActionStatus.Succeeded or EditorActionStatus.Running)
        {
            throw new ArgumentException("A failure result requires a failure status.", nameof(status));
        }
        return new EditorActionResult(status, message, diagnostic, []);
    }

    /// <summary>
    /// Preserves the shared history outcome when an action performs Undo, Redo or rollback.
    /// </summary>
    /// <param name="result">
    /// The completed history transition.
    /// </param>
    /// <returns>
    /// Success or a failure containing the original history explanation.
    /// </returns>
    public static EditorActionResult FromHistory(EditorHistoryResult result)
        => result.succeeded ? Success() : Failure(EditorActionStatus.Failed, result.message);

    internal static EditorActionResult PendingEdit(Guid operationID)
        => new(EditorActionStatus.Running, string.Empty, null, [], operationID);
}
