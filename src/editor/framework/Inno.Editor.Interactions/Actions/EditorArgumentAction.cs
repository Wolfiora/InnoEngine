using System;

namespace Inno.Editor.Interactions;

/// <summary>
/// Defines an editor action whose explicit argument supplies its input independently of a menu target.
/// </summary>
/// <typeparam name="TArgument">
/// The command argument type accepted by the action.
/// </typeparam>
public abstract class EditorArgumentAction<TArgument> : EditorAction
{
    internal sealed override Type argumentType => typeof(TArgument);

    /// <summary>
    /// Evaluates whether the action can currently execute.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The typed availability, or an InvalidArguments refusal when the argument does not match.
    /// </returns>
    protected sealed override EditorActionAvailability Query(EditorActionContext context)
        => context.argument is TArgument argument
           ? Query(new EditorActionArgumentContext<TArgument>(context, argument))
           : new EditorActionAvailability(EditorActionStatus.InvalidArguments, MISMATCH);

    /// <summary>
    /// Evaluates the action for a typed argument.
    /// </summary>
    /// <param name="context">
    /// The typed contextual request.
    /// </param>
    /// <returns>
    /// The current execution availability and its explicit refusal reason.
    /// </returns>
    protected virtual EditorActionAvailability Query(EditorActionArgumentContext<TArgument> context) => new EditorActionAvailability();

    /// <summary>
    /// Describes how presentation clients display the action for the untyped context.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    /// <returns>
    /// The typed presentation, or hidden when the context does not match the declared types.
    /// </returns>
    protected sealed override EditorActionPresentation Describe(EditorActionContext context)
        => context.argument is TArgument argument
           ? Describe(new EditorActionArgumentContext<TArgument>(context, argument))
           : new EditorActionPresentation(false);

    /// <summary>
    /// Describes how presentation clients display the action for a typed argument. Visibility never affects execution.
    /// </summary>
    /// <param name="context">
    /// The contextual request.
    /// </param>
    /// <returns>
    /// The current visibility, check state, and contextual label.
    /// </returns>
    protected virtual EditorActionPresentation Describe(EditorActionArgumentContext<TArgument> context)
        => new EditorActionPresentation(true);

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
        if (context.argument is not TArgument argument)
        {
            throw new InvalidOperationException($"Editor action '{GetType().FullName}' requires argument '{typeof(TArgument).FullName}'.");
        }

        return Execute(new EditorActionArgumentContext<TArgument>(context, argument));
    }

    /// <summary>
    /// Executes the action for a typed argument.
    /// </summary>
    /// <param name="context">
    /// The typed contextual request.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected abstract EditorActionResult Execute(EditorActionArgumentContext<TArgument> context);
}
