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
    /// <summary>
    /// Reports successful completion with independently copied output references.
    /// </summary>
    /// <param name="objects">
    /// Live references created or selected by this operation.
    /// </param>
    public EditorActionResult(params EditorObjectReference[] objects)
        : this(EditorActionStatus.Succeeded, string.Empty, null, objects) {}

    /// <summary>
    /// Preserves the shared history outcome when an action performs Undo, Redo or rollback.
    /// </summary>
    /// <param name="result">
    /// The completed history transition.
    /// </param>
    public EditorActionResult(EditorHistoryResult result)
        : this(result.succeeded ? EditorActionStatus.Succeeded : EditorActionStatus.Failed, result.message, null, [])
    {
        if (!result.succeeded)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(result.message);
        }
    }

    /// <summary>
    /// Reports an accepted action whose outcome is produced on a later Editor frame.
    /// </summary>
    /// <param name="completion">
    /// The owner-thread task producing the final result; it must not produce another running result.
    /// </param>
    public EditorActionResult(Task<EditorActionResult> completion)
        : this(EditorActionStatus.Running, string.Empty, null, [], completion: completion)
    {
        ArgumentNullException.ThrowIfNull(completion);
    }

    internal EditorActionResult(Guid operationID)
        : this(EditorActionStatus.Running, string.Empty, null, [], operationID) {}

    /// <summary>
    /// Reports successful completion with independently owned named values and object references.
    /// </summary>
    /// <param name="values">
    /// Named text values; keys must be nonempty and values must not be null. The dictionary is copied synchronously.
    /// </param>
    /// <param name="objects">
    /// Objects owning or produced by the operation; references are copied without retaining instances.
    /// </param>
    public EditorActionResult(
        IReadOnlyDictionary<string, string> values,
        params EditorObjectReference[] objects
    ) : this(values, null, objects) {}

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
    [ScriptingApiIgnore]
    public EditorActionResult(
        IReadOnlyDictionary<string, string> values,
        EditorActionArtifact? artifact,
        params EditorObjectReference[] objects
    ) : this(EditorActionStatus.Succeeded, string.Empty, null, objects, values: values, artifact: artifact)
    {
        ArgumentNullException.ThrowIfNull(values);
        foreach ((string key, string value) in values)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(value);
        }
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
    /// <exception cref="ArgumentException">
    /// The status describes success or the explanation is empty.
    /// </exception>
    public EditorActionResult(
        EditorActionStatus status,
        string message,
        Diagnostic? diagnostic = null
    ) : this(status, message, diagnostic, [])
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        if (!Enum.IsDefined(status) || status is EditorActionStatus.Succeeded or EditorActionStatus.Running)
        {
            throw new ArgumentException("A failure result requires a failure status.", nameof(status));
        }
    }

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
        ArgumentNullException.ThrowIfNull(objects);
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
}
