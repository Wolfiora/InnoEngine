using System;
using System.Collections.Generic;
using System.Linq;

namespace Inno.Editor.Interactions;

/// <summary>
/// Requests one declared query with explicit targets, an optional JSON argument and a bounded page.
/// </summary>
public sealed class EditorQueryRequest
{
    /// <summary>
    /// Creates a query request.
    /// </summary>
    /// <param name="query">
    /// The declared query identifier.
    /// </param>
    /// <param name="targets">
    /// Exact target references, at most one thousand; null means none.
    /// </param>
    /// <param name="argumentJson">
    /// The argument in Editor value JSON, or null when the query takes no argument.
    /// </param>
    /// <param name="offset">
    /// The non-negative number of entries to skip.
    /// </param>
    /// <param name="count">
    /// The page size, from one through one thousand.
    /// </param>
    /// <param name="expectedGeneration">
    /// Reject the request when the declaring catalog has been replaced.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The identifier is blank, the argument exceeds one mebibyte or there are too many targets.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The page is invalid.
    /// </exception>
    public EditorQueryRequest(
        string query,
        IReadOnlyList<EditorObjectReference>? targets = null,
        string? argumentJson = null,
        int offset = 0,
        int count = 100,
        Guid? expectedGeneration = null
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 1000);
        EditorObjectReference[] owned = targets?.ToArray() ?? [];
        if (owned.Length > 1000 || argumentJson is { Length: > 1_048_576 } || argumentJson is { } json && string.IsNullOrWhiteSpace(json))
        {
            throw new ArgumentException("A query request requires bounded targets and a nonblank bounded argument.");
        }
        this.query = query;
        this.targets = Array.AsReadOnly(owned);
        this.argumentJson = argumentJson;
        this.offset = offset;
        this.count = count;
        this.expectedGeneration = expectedGeneration;
    }

    /// <summary>
    /// Gets the declared query identifier.
    /// </summary>
    public string query { get; }

    /// <summary>
    /// Gets the explicit targets in request order.
    /// </summary>
    public IReadOnlyList<EditorObjectReference> targets { get; }

    /// <summary>
    /// Gets the JSON argument, or null.
    /// </summary>
    public string? argumentJson { get; }

    /// <summary>
    /// Gets the number of entries to skip.
    /// </summary>
    public int offset { get; }

    /// <summary>
    /// Gets the page size.
    /// </summary>
    public int count { get; }

    /// <summary>
    /// Gets the optional catalog generation required to resolve the query.
    /// </summary>
    public Guid? expectedGeneration { get; }
}
