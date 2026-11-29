using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Editor.Interactions;

/// <summary>
/// Owns an explicit action request without retaining live targets, arguments or plugin types.
/// </summary>
/// <remarks>
/// Targets are resolved in the receiving Editor session. Arguments use Core Serialization and are
/// decoded only against a matching action declaration in the current generation. Creating or
/// retaining a request does not acquire a document, history transaction or extension lease.
/// </remarks>
public sealed class EditorActionRequest
{
    private readonly byte[] m_arguments;

    /// <summary>
    /// Creates a request for an action without an argument.
    /// </summary>
    /// <param name="action">
    /// The stable action identifier.
    /// </param>
    /// <param name="targets">
    /// Explicit ordered targets; the first is primary. Null means no targets.
    /// </param>
    /// <param name="area">
    /// The declared routing area, independent of current window focus.
    /// </param>
    /// <param name="expectedGeneration">
    /// A required catalog generation, or empty to resolve against the current generation.
    /// </param>
    public EditorActionRequest(
        string action,
        IReadOnlyList<EditorObjectReference>? targets = null,
        string area = "editor/global",
        Guid expectedGeneration = default
    ) : this(action, string.Empty, ReadOnlySpan<byte>.Empty, targets, area, expectedGeneration) {}

    /// <summary>
    /// Copies an encoded request for transport or deferred owner-thread dispatch.
    /// </summary>
    /// <param name="action">
    /// The stable action identifier.
    /// </param>
    /// <param name="argumentContract">
    /// The exact argument contract from the action descriptor, or empty for no argument.
    /// </param>
    /// <param name="arguments">
    /// A Core Serialization root containing an argument member, or empty for no argument.
    /// </param>
    /// <param name="targets">
    /// Explicit ordered targets; the first is primary. Null means no targets.
    /// </param>
    /// <param name="area">
    /// The declared routing area, independent of current window focus.
    /// </param>
    /// <param name="expectedGeneration">
    /// A required catalog generation, or empty to resolve against the current generation.
    /// </param>
    /// <exception cref="ArgumentException">
    /// An identifier is empty, targets are invalid or repeated, or only one argument field is supplied.
    /// </exception>
    public EditorActionRequest(
        string action,
        string argumentContract,
        ReadOnlySpan<byte> arguments,
        IReadOnlyList<EditorObjectReference>? targets = null,
        string area = "editor/global",
        Guid expectedGeneration = default
    ) : this(action, argumentContract, arguments, targets, area, expectedGeneration, null) {}

    /// <summary>
    /// Creates a structured request decoded only against the selected action's declared Core metadata.
    /// </summary>
    /// <param name="action">
    /// The stable action identifier.
    /// </param>
    /// <param name="argumentContract">
    /// Exact contract from the current action descriptor; arbitrary CLR type activation is not supported.
    /// </param>
    /// <param name="argumentJson">
    /// A JSON argument value, bounded to 1,048,576 characters and 64 nesting levels. Byte arrays use Base64 strings;
    /// enums use declared names and TypeRef values use stable GUIDs. Unknown or repeated object members are rejected.
    /// </param>
    /// <param name="targets">
    /// Explicit ordered identities, copied without retaining domain objects.
    /// </param>
    /// <param name="area">
    /// Explicit routing area, independent of window focus.
    /// </param>
    /// <param name="expectedGeneration">
    /// Required catalog generation, or empty for current-generation resolution.
    /// </param>
    /// <exception cref="ArgumentException">
    /// An identifier or payload is empty, the payload is oversized, or targets are invalid or repeated.
    /// </exception>
    /// <remarks>
    /// Construction is thread-independent and does not instantiate plugin types. Query and execution decode on the
    /// workspace owner thread and report invalid arguments without performing the action or creating History.
    /// </remarks>
    public EditorActionRequest(
        string action,
        string argumentContract,
        string argumentJson,
        IReadOnlyList<EditorObjectReference>? targets = null,
        string area = "editor/global",
        Guid expectedGeneration = default
    ) : this(action, argumentContract, ReadOnlySpan<byte>.Empty, targets, area, expectedGeneration, argumentJson)
    {
        ArgumentNullException.ThrowIfNull(argumentJson);
    }

    private EditorActionRequest(
        string action,
        string argumentContract,
        ReadOnlySpan<byte> arguments,
        IReadOnlyList<EditorObjectReference>? targets,
        string area,
        Guid expectedGeneration,
        string? argumentJson
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        ArgumentNullException.ThrowIfNull(argumentContract);
        if (argumentJson is null && arguments.IsEmpty != (argumentContract.Length == 0))
        {
            throw new ArgumentException("An encoded argument requires both its contract and its payload.");
        }
        if (argumentJson is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(argumentContract);
            ArgumentException.ThrowIfNullOrWhiteSpace(argumentJson);
            if (argumentJson.Length > 1_048_576 || !arguments.IsEmpty)
            {
                throw new ArgumentException("JSON arguments require one bounded payload.", nameof(argumentJson));
            }
        }
        EditorObjectReference[] copied = targets?.ToArray() ?? [];
        var seen = new HashSet<EditorObjectReference>();
        foreach (EditorObjectReference target in copied)
        {
            if (!target.runtimeIdentity.domainID.isValid || target.persistentID == Guid.Empty || !seen.Add(target))
            {
                throw new ArgumentException("Action targets must be valid and distinct.", nameof(targets));
            }
        }
        this.action = action;
        this.area = area;
        this.argumentContract = argumentContract;
        this.expectedGeneration = expectedGeneration;
        this.argumentJson = argumentJson;
        this.targets = Array.AsReadOnly(copied);
        m_arguments = arguments.ToArray();
    }

    /// <summary>
    /// Gets the stable action identifier.
    /// </summary>
    public string action { get; }

    /// <summary>
    /// Gets the explicit routing area.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets ordered target identities, independent of mutable UI selection.
    /// </summary>
    public IReadOnlyList<EditorObjectReference> targets { get; }

    /// <summary>
    /// Gets the exact declared argument contract, or empty for no argument.
    /// </summary>
    public string argumentContract { get; }

    /// <summary>
    /// Gets the immutable JSON argument, or null when this request uses Core binary bytes or no argument.
    /// </summary>
    public string? argumentJson { get; }

    /// <summary>
    /// Gets the required catalog generation, or empty for current-generation resolution.
    /// </summary>
    public Guid expectedGeneration { get; }

    /// <summary>
    /// Copies the argument payload without borrowing the request's storage.
    /// </summary>
    /// <returns>
    /// Independently owned Core bytes; no argument produces an empty array.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// This request carries argumentJson instead of a Core binary payload.
    /// </exception>
    public byte[] ReadArguments()
        => argumentJson is null
           ? (byte[])m_arguments.Clone()
           : throw new InvalidOperationException("This request carries JSON arguments.");

    internal ReadOnlySpan<byte> argumentBytes => m_arguments;
}
