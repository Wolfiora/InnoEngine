using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines one automatically discovered operation. Client-owned edits group successive calls into one history transaction.
/// </summary>
public abstract class EditorAction : IDisposable
{
    private bool m_isDisposed;

    /// <summary>
    /// Gets the required target type, or <see langword="null"/> for a targetless action.
    /// </summary>
    public virtual Type? targetType => null;

    /// <summary>
    /// Releases resources owned by this discovered action after in-flight calls and client edits have ended.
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

    internal virtual Type? argumentType => null;

    /// <summary>
    /// Evaluates the action for the supplied context.
    /// </summary>
    /// <param name="context">
    /// The editor, area, target, and optional argument for the query.
    /// </param>
    /// <returns>
    /// The current presentation and availability state.
    /// </returns>
    protected virtual EditorActionState Query(EditorActionContext context) => EditorActionState.enabled;

    /// <summary>
    /// Executes the action for the supplied context.
    /// </summary>
    /// <param name="context">
    /// The editor, area, target, and optional argument for the operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected abstract EditorActionResult Execute(EditorActionContext context);

    /// <summary>
    /// Releases constructor-owned resources on the workspace owner thread during generation retirement.
    /// </summary>
    protected virtual void OnDispose() {}

    internal EditorActionState QueryInternal(EditorActionContext context)
    {
        ObjectDisposedException.ThrowIf(m_isDisposed, this);
        return Query(context);
    }

    internal EditorActionResult ExecuteInternal(EditorActionContext context)
    {
        ObjectDisposedException.ThrowIf(m_isDisposed, this);
        return Execute(context);
    }
}

/// <summary>
/// Defines a target action that requires one strongly typed command argument.
/// </summary>
/// <typeparam name="TTarget">
/// The target type accepted by the action.
/// </typeparam>
/// <typeparam name="TArgument">
/// The command argument type accepted by the action.
/// </typeparam>
public abstract class EditorAction<TTarget, TArgument> : EditorAction
{
    /// <summary>
    /// Gets the concrete type handled by this extension implementation.
    /// </summary>
    public sealed override Type targetType => typeof(TTarget);

    internal sealed override Type argumentType => typeof(TArgument);

    /// <summary>
    /// Evaluates the operation's current availability and presentation state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected sealed override EditorActionState Query(EditorActionContext context)
        => TryCreate(
            context,
            out EditorActionContext<TTarget, TArgument> typed
        ) ? Query(typed) : EditorActionState.hidden;

    /// <summary>
    /// Evaluates the action for a typed target and argument.
    /// </summary>
    /// <param name="context">
    /// The typed contextual request.
    /// </param>
    /// <returns>
    /// The current presentation and availability state.
    /// </returns>
    protected virtual EditorActionState Query(EditorActionContext<TTarget, TArgument> context) => EditorActionState.enabled;

    /// <summary>
    /// Applies the editor action to the supplied interaction context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected sealed override EditorActionResult Execute(EditorActionContext context)
    {
        if (!TryCreate(context, out EditorActionContext<TTarget, TArgument> typed))
        {
            throw new InvalidOperationException(
                $"Editor action '{GetType().FullName}' requires target '{typeof(TTarget).FullName}' " + $"and argument '{typeof(TArgument).FullName}'."
            );
        }

        return Execute(typed);
    }

    /// <summary>
    /// Executes the action for a typed target and argument.
    /// </summary>
    /// <param name="context">
    /// The typed contextual request.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected abstract EditorActionResult Execute(EditorActionContext<TTarget, TArgument> context);

    private static bool TryCreate(
        EditorActionContext context,
        out EditorActionContext<TTarget, TArgument> typed
    ) {
        if (context.target is TTarget target && context.argument is TArgument argument)
        {
            typed = new EditorActionContext<TTarget, TArgument>(context, target, argument);
            return true;
        }

        typed = null!;
        return false;
    }
}

/// <summary>
/// Defines a discoverable action whose target must be assignable to a specific reference type.
/// </summary>
/// <typeparam name="TTarget">
/// The target type accepted by the action.
/// </typeparam>
public abstract class EditorAction<TTarget> : EditorAction
{
    /// <summary>
    /// Gets the concrete type handled by this extension implementation.
    /// </summary>
    public sealed override Type targetType => typeof(TTarget);

    /// <summary>
    /// Evaluates the operation's current availability and presentation state.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected sealed override EditorActionState Query(EditorActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.target is TTarget target ? Query(new EditorActionContext<TTarget>(context, target)) : EditorActionState.hidden;
    }

    /// <summary>
    /// Evaluates the action for a strongly typed target.
    /// </summary>
    /// <param name="context">
    /// The contextual request containing the typed target.
    /// </param>
    /// <returns>
    /// The current presentation and availability state.
    /// </returns>
    protected virtual EditorActionState Query(EditorActionContext<TTarget> context) => EditorActionState.enabled;

    /// <summary>
    /// Applies the editor action to the supplied interaction context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected sealed override EditorActionResult Execute(EditorActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.target is not TTarget target)
        {
            throw new InvalidOperationException($"Editor action '{GetType().FullName}' requires target '{typeof(TTarget).FullName}'.");
        }

        return Execute(new EditorActionContext<TTarget>(context, target));
    }

    /// <summary>
    /// Executes the action for a strongly typed target.
    /// </summary>
    /// <param name="context">
    /// The contextual request containing the typed target.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected abstract EditorActionResult Execute(EditorActionContext<TTarget> context);
}
