using System;
using System.Threading.Tasks;

namespace Inno.Editor.Interactions;

/// <summary>
/// Captures a detached page without blocking the Editor while an isolated worker responds.
/// </summary>
/// <typeparam name="TResult">
/// The detached result type.
/// </typeparam>
public abstract class EditorAsyncQuery<TResult> : EditorQuery
{
    internal sealed override Type? argumentType => null;

    internal sealed override Type resultType => typeof(TResult);

    /// <summary>
    /// Starts the read on the Editor thread.
    /// </summary>
    /// <param name="context">
    /// The requested page and targets.
    /// </param>
    /// <returns>
    /// The pending snapshot.
    /// </returns>
    protected abstract Task<TResult> CaptureAsync(EditorQueryContext context);

    /// <inheritdoc/>
    private protected sealed override object CaptureCore(
        EditorQueryContext context,
        object? argument
    ) => EditorQueryResult.FromTask(CaptureAsync(context));
}

/// <summary>
/// Starts a read on the Editor thread and returns detached data without blocking on a worker.
/// </summary>
/// <typeparam name="TArgument">
/// Input decoded on the owner thread.
/// </typeparam>
/// <typeparam name="TResult">
/// Immutable or independently owned result.
/// </typeparam>
public abstract class EditorAsyncQuery<TArgument, TResult> : EditorQuery
{
    internal sealed override Type argumentType => typeof(TArgument);
    internal sealed override Type resultType => typeof(TResult);

    /// <summary>
    /// Captures the worker and request before yielding. Continuations must not access live Editor objects.
    /// </summary>
    /// <param name="context">
    /// The decoded argument, targets and page.
    /// </param>
    /// <returns>
    /// The pending snapshot.
    /// </returns>
    protected abstract Task<TResult> CaptureAsync(EditorQueryContext<TArgument> context);

    /// <inheritdoc/>
    private protected sealed override object CaptureCore(
        EditorQueryContext context,
        object? argument
    ) => EditorQueryResult.FromTask(
        CaptureAsync(
            new EditorQueryContext<TArgument>(context.targets, context.offset, context.count, (TArgument)argument!)
        )
    );
}
