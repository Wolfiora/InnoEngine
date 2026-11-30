using System;
using System.Collections.Generic;

namespace Inno.Editor.Interactions;

/// <summary>
/// Describes one read-only query invocation on the Editor owner thread.
/// </summary>
/// <remarks>
/// Targets are exact references supplied by the caller; queries resolve them through their own domain owner and never
/// rebind by name. The context is valid only during the capture call. Derivation is restricted to
/// <see cref="EditorQueryContext{TArgument}"/> through the internal constructor.
/// </remarks>
public class EditorQueryContext
{
    internal EditorQueryContext(
        IReadOnlyList<EditorObjectReference> targets,
        int offset,
        int count
    ) {
        this.targets = targets;
        this.offset = offset;
        this.count = count;
    }

    /// <summary>
    /// Gets the explicit targets in request order.
    /// </summary>
    public IReadOnlyList<EditorObjectReference> targets { get; }

    /// <summary>
    /// Gets the non-negative number of entries to skip.
    /// </summary>
    public int offset { get; }

    /// <summary>
    /// Gets the maximum page size, from one through one thousand.
    /// </summary>
    public int count { get; }

    /// <summary>
    /// Gets the single explicit target.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The request did not supply exactly one target.
    /// </exception>
    public EditorObjectReference target
        => targets.Count == 1 ? targets[0] : throw new ArgumentException("This query requires exactly one explicit target.");
}

/// <summary>
/// Describes one query invocation with its decoded argument.
/// </summary>
/// <typeparam name="TArgument">
/// The declared argument type.
/// </typeparam>
public sealed class EditorQueryContext<TArgument> : EditorQueryContext
{
    internal EditorQueryContext(
        IReadOnlyList<EditorObjectReference> targets,
        int offset,
        int count,
        TArgument argument
    ) : base(targets, offset, count)
    {
        this.argument = argument;
    }

    /// <summary>
    /// Gets the decoded argument owned by this invocation.
    /// </summary>
    public TArgument argument { get; }
}
