using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Base contract for read-only Editor queries declared with <see cref="EditorQueryAttribute"/>.
/// </summary>
/// <remarks>
/// Queries run on the Editor owner thread, must not record History, open documents or change domain state, and return
/// independently owned neutral snapshots that remain readable after later edits or plugin retirement.
/// Derive from <see cref="EditorQuery{TResult}"/> or <see cref="EditorQuery{TArgument, TResult}"/>.
/// </remarks>
public abstract class EditorQuery : IDisposable
{
    private bool m_isDisposed;

    /// <summary>
    /// Restricts derivation to the typed query bases in this assembly.
    /// </summary>
    private protected EditorQuery() {}

    /// <summary>
    /// Releases resources owned by this query when its catalog generation retires.
    /// </summary>
    public void Dispose()
    {
        if (m_isDisposed)
        {
            return;
        }
        OnDispose();
        m_isDisposed = true;
        GC.SuppressFinalize(this);
    }

    internal abstract Type? argumentType { get; }

    internal abstract Type resultType { get; }

    /// <summary>
    /// Releases query-owned resources. The default implementation owns none.
    /// </summary>
    protected virtual void OnDispose() {}

    internal object? CaptureInternal(
        EditorQueryContext context,
        object? argument
    ) {
        ObjectDisposedException.ThrowIf(m_isDisposed, this);
        return CaptureCore(context, argument);
    }

    /// <summary>
    /// Captures the result with the decoded argument.
    /// </summary>
    /// <param name="context">
    /// The invocation's explicit targets and page.
    /// </param>
    /// <param name="argument">
    /// The decoded argument, or <see langword="null"/> for queries without one.
    /// </param>
    /// <returns>
    /// An independently owned snapshot.
    /// </returns>
    private protected abstract object? CaptureCore(
        EditorQueryContext context,
        object? argument
    );
}

/// <summary>
/// Base class for a query without an argument.
/// </summary>
/// <typeparam name="TResult">
/// The neutral snapshot type returned to callers.
/// </typeparam>
public abstract class EditorQuery<TResult> : EditorQuery
{
    internal sealed override Type? argumentType => null;

    internal sealed override Type resultType => typeof(TResult);

    /// <summary>
    /// Captures the query result.
    /// </summary>
    /// <param name="context">
    /// The invocation's explicit targets and page.
    /// </param>
    /// <returns>
    /// An independently owned snapshot.
    /// </returns>
    protected abstract TResult Capture(EditorQueryContext context);

    /// <inheritdoc/>
    private protected sealed override object? CaptureCore(
        EditorQueryContext context,
        object? argument
    ) => Capture(context);
}

/// <summary>
/// Base class for a query with a declared argument decoded through the shared Editor value contracts.
/// </summary>
/// <typeparam name="TArgument">
/// The argument type, described to automation clients like action arguments.
/// </typeparam>
/// <typeparam name="TResult">
/// The neutral snapshot type returned to callers.
/// </typeparam>
public abstract class EditorQuery<TArgument, TResult> : EditorQuery
{
    internal sealed override Type argumentType => typeof(TArgument);

    internal sealed override Type resultType => typeof(TResult);

    /// <summary>
    /// Captures the query result.
    /// </summary>
    /// <param name="context">
    /// The invocation's explicit targets, page and decoded argument.
    /// </param>
    /// <returns>
    /// An independently owned snapshot.
    /// </returns>
    protected abstract TResult Capture(EditorQueryContext<TArgument> context);

    /// <inheritdoc/>
    private protected sealed override object? CaptureCore(
        EditorQueryContext context,
        object? argument
    ) => Capture(
        new EditorQueryContext<TArgument>(context.targets, context.offset, context.count, (TArgument)argument!)
    );
}
