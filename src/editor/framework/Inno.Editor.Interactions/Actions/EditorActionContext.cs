using System;
using System.Collections.Generic;
using System.Threading;
using Inno.Editor.Core;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides contextual state to an editor action.
/// </summary>
/// <remarks>
/// The typed action contexts derive from this class to add a strongly typed target or argument. It has no overridable members.
/// Targets and history are borrowed for the owner-thread callback. Declare domain services as constructor dependencies;
/// this context does not expose the Editor host, presentation state or a service locator.
/// </remarks>
public class EditorActionContext
{
    /// <summary>
    /// Creates an action request.
    /// </summary>
    /// <param name="editor">
    /// The shared passive editor context.
    /// </param>
    /// <param name="interactions">
    /// The active interaction entry point.
    /// </param>
    /// <param name="area">
    /// The stable interaction area issuing the request.
    /// </param>
    /// <param name="target">
    /// The optional object the action operates on.
    /// </param>
    /// <param name="argument">
    /// An optional placement-specific argument.
    /// </param>
    /// <param name="targets">
    /// Explicit borrowed targets for this callback, or null to use the primary target alone.
    /// </param>
    /// <param name="isPresentation">
    /// Whether the in-process caller requests presentation feedback after success.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancellation owned by the requesting operation.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name = "editor"/> or <paramref name="interactions"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="area"/> is empty.
    /// </exception>
    internal EditorActionContext(
        EditorContext editor,
        EditorInteractions interactions,
        string area,
        object? target = null,
        object? argument = null,
        IReadOnlyList<object>? targets = null,
        bool isPresentation = false,
        CancellationToken cancellationToken = default
    ) {
        ArgumentNullException.ThrowIfNull(editor);
        ArgumentNullException.ThrowIfNull(interactions);
        this.editor = editor;
        this.interactions = interactions;
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        this.area = area;
        this.target = target;
        this.argument = argument;
        this.targets = targets ?? Array.AsReadOnly<object>(target is null ? [] : [target]);
        this.cancellationToken = cancellationToken;
        this.isPresentation = isPresentation;
        this.operationID = interactions.currentEditID;
        this.clientID = interactions.currentClientID;
    }

    /// <summary>
    /// Gets the owning continuous edit identity, or empty for an ordinary discrete request.
    /// </summary>
    /// <remarks>
    /// Domain history handlers can use this neutral identity as a merge boundary within one caller's edit.
    /// It grants no authority to commit or cancel the operation; the client retains that ownership.
    /// </remarks>
    public Guid operationID { get; }

    /// <summary>
    /// Gets the requesting client's workspace identity, or empty for an unowned discrete invocation.
    /// </summary>
    /// <remarks>
    /// Features use this identity to authorize client-owned activities. It is not a cross-workspace handle.
    /// Actions creating activities must reject an empty identity and retire them when the client disconnects.
    /// </remarks>
    public Guid clientID { get; }

    /// <summary>
    /// Gets the transactional history used to record reversible mutations performed by this action.
    /// </summary>
    public IEditorHistory history => interactions.history;

    /// <summary>
    /// Gets the stable interaction area.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the contextual action target.
    /// </summary>
    public object? target { get; }

    /// <summary>
    /// Gets explicitly supplied targets for this callback; do not retain them across frames or generations.
    /// </summary>
    public IReadOnlyList<object> targets { get; }

    /// <summary>
    /// Gets the request cancellation token; implementations check it before publishing domain changes.
    /// </summary>
    public CancellationToken cancellationToken { get; }

    /// <summary>
    /// Stages the current continuous action for replay as a single independent request on commit.
    /// </summary>
    /// <param name="key">
    /// Stable identity of the property set within this action and its ordered targets.
    /// </param>
    /// <param name="cancellationToken">
    /// Canceled on commit, rollback or retirement. Use only to scope temporary presentation.
    /// </param>
    /// <returns>
    /// False outside the executing gesture, after a mutation, or if its preview identity has changed.
    /// </returns>
    /// <remarks>
    /// Call during execution only. Preview updates must leave the authoritative state unchanged.
    /// The last successful request runs again with an empty operation identity and normal history admission.
    /// </remarks>
    public bool TryStagePreview(
        string key,
        out CancellationToken cancellationToken
    ) {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return interactions.TryStagePreview(operationID, key, out cancellationToken);
    }

    /// <summary>
    /// Registers the owner of an asynchronous continuous edit. The callback runs once after the
    /// empty client transaction closes and receives true for commit or false for cancellation.
    /// </summary>
    /// <param name="key">
    /// Stable identity of the edited fields.
    /// </param>
    /// <param name="finish">
    /// Completes or compensates the acknowledged changes.
    /// </param>
    /// <returns>
    /// Whether the current gesture owns this update.
    /// </returns>
    public bool TryBindContinuousEdit(
        string key,
        Func<bool, EditorActionResult> finish
    ) {
        ArgumentNullException.ThrowIfNull(finish);
        return interactions.TryBindContinuousEdit(operationID, key, finish);
    }

    /// <summary>
    /// Gets the optional action argument.
    /// </summary>
    internal object? argument { get; }

    internal EditorContext editor { get; }

    internal EditorInteractions interactions { get; }

    internal bool isPresentation { get; }
}

/// <summary>
/// Provides a strongly typed target to an editor action implementation.
/// </summary>
/// <typeparam name="TTarget">
/// The target type required by the action.
/// </typeparam>
public sealed class EditorActionContext<TTarget> : EditorActionContext
{
    internal EditorActionContext(
        EditorActionContext context,
        TTarget target
    ) : base(
        context.editor,
        context.interactions,
        context.area,
        target,
        context.argument,
        context.targets,
        context.isPresentation,
        context.cancellationToken
    )
    {
        this.target = target;
    }

    /// <summary>
    /// Gets the strongly typed action target.
    /// </summary>
    public new TTarget target { get; }
}

/// <summary>
/// Provides a strongly typed target and action argument to an editor action.
/// </summary>
/// <typeparam name="TTarget">
/// The target type required by the action.
/// </typeparam>
/// <typeparam name="TArgument">
/// The action argument type required by the action.
/// </typeparam>
public sealed class EditorActionContext<TTarget, TArgument> : EditorActionContext
{
    internal EditorActionContext(
        EditorActionContext context,
        TTarget target,
        TArgument argument
    ) : base(
        context.editor,
        context.interactions,
        context.area,
        target,
        argument,
        context.targets,
        context.isPresentation,
        context.cancellationToken
    )
    {
        this.target = target;
        this.argument = argument;
    }

    /// <summary>
    /// Gets the strongly typed action target.
    /// </summary>
    public new TTarget target { get; }

    /// <summary>
    /// Gets the strongly typed action argument.
    /// </summary>
    public new TArgument argument { get; }
}
