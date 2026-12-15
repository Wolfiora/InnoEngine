using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using System.Threading.Tasks;
using Inno.Core.Diagnostics;
using Inno.Scripting.Api;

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
        Guid operationID = default,
        IReadOnlyDictionary<string, string>? values = null,
        Task<EditorActionResult>? completion = null,
        EditorActionArtifact? artifact = null
    ) {
        this.status = status;
        this.message = message;
        this.diagnostic = diagnostic;
        this.objects = Array.AsReadOnly((EditorObjectReference[])objects.Clone());
        this.operationID = operationID;
        this.values = new ReadOnlyDictionary<string, string>(
            values is null ? new Dictionary<string, string>() : new Dictionary<string, string>(values, StringComparer.Ordinal)
        );
        this.completion = completion;
        this.artifact = artifact;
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
    /// Gets copied named domain identifiers or text produced by this action, without retaining domain objects.
    /// </summary>
    /// <remarks>
    /// Keys are defined by the action contract. These values do not grant ownership or make a retired target valid.
    /// </remarks>
    public IReadOnlyDictionary<string, string> values { get; }

    /// <summary>
    /// Gets optional artifact metadata and any buffer still available to the action's consumer.
    /// </summary>
    [JsonIgnore]
    [ScriptingApiIgnore]
    public EditorActionArtifact? artifact { get; }

    /// <summary>
    /// Gets the final outcome of an action that finishes on a later Editor frame, or null when this result is final.
    /// </summary>
    /// <remarks>
    /// The task produces a result that is never <see cref="EditorActionStatus.Running"/>. Transports observe its
    /// completion on the Editor owner thread; callers that do not await it observe only that the action was accepted.
    /// </remarks>
    [JsonIgnore]
    public Task<EditorActionResult>? completion { get; }

    /// <summary>
    /// Reports successful completion with independently owned named values and object references.
    /// </summary>
    /// <param name="values">
    /// Named text values; keys must be nonempty and values must not be null. The dictionary is copied synchronously.
    /// </param>
    /// <param name="objects">
    /// Objects owning or produced by the operation; references are copied without retaining instances.
    /// </param>
    /// <returns>
    /// An immutable completed result readable after plugin retirement.
    /// </returns>
    public static EditorActionResult SuccessWithValues(
        IReadOnlyDictionary<string, string> values,
        params EditorObjectReference[] objects
    ) => SuccessWithArtifact(values, null, objects);

    /// <summary>
    /// Reports successful completion with a neutral artifact and independently copied values.
    /// </summary>
    /// <param name="values">
    /// Named text values; keys must be nonempty and values must not be null.
    /// </param>
    /// <param name="artifact">
    /// The immutable output, or null if the action produced none.
    /// </param>
    /// <param name="objects">
    /// Live references produced by this action.
    /// </param>
    /// <returns>
    /// An independently readable successful result.
    /// </returns>
    [ScriptingApiIgnore]
    public static EditorActionResult SuccessWithArtifact(
        IReadOnlyDictionary<string, string> values,
        EditorActionArtifact? artifact,
        params EditorObjectReference[] objects
    ) {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(objects);
        foreach ((string key, string value) in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(value);
        }
        return new EditorActionResult(EditorActionStatus.Succeeded, string.Empty, null, objects, values: values, artifact: artifact);
    }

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

    internal static EditorActionResult FromHistory(ValueTask<EditorHistoryResult> transition)
        => transition.IsCompletedSuccessfully
           ? FromHistory(transition.Result)
           : Pending(CompleteHistoryAsync(transition));

    private static async Task<EditorActionResult> CompleteHistoryAsync(ValueTask<EditorHistoryResult> transition)
        => FromHistory(await transition.ConfigureAwait(false));

    /// <summary>
    /// Reports an accepted action whose outcome is produced on a later Editor frame.
    /// </summary>
    /// <param name="completion">
    /// The task producing the final result; it must not produce another running result.
    /// </param>
    /// <returns>
    /// A running result that transports wait on until <paramref name="completion"/> finishes.
    /// </returns>
    /// <remarks>
    /// Routed actions translate cancellation and faults into terminal results and publish diagnostics
    /// on the Editor owner thread.
    /// </remarks>
    public static EditorActionResult Pending(Task<EditorActionResult> completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
        return new EditorActionResult(EditorActionStatus.Running, string.Empty, null, [], completion: completion);
    }

    internal static EditorActionResult PendingEdit(Guid operationID)
        => new(EditorActionStatus.Running, string.Empty, null, [], operationID);
}
