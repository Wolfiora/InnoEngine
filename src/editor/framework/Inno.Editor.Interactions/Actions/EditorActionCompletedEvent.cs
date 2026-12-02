using System;
using Inno.Core.Events;

namespace Inno.Editor.Interactions;

/// <summary>
/// Reports successful action completion on the workspace owner thread.
/// </summary>
/// <remarks>
/// The event is emitted once for an immediate success or when a later owner-thread flush observes a successful
/// pending completion. It is never emitted by a task-completion callback. Failed, canceled and still-running results
/// are not reported. The immutable result does not retain plugin instances. An enclosing transaction may still roll
/// back; resolve returned identities again before using them. Subscribers own and retire their Core Event hubs.
/// Observer failures are diagnosed separately and cannot change the action result.
/// </remarks>
public sealed class EditorActionCompletedEvent : Event
{
    internal EditorActionCompletedEvent(
        string action,
        string area,
        EditorActionResult result,
        bool isPresentation
    ) {
        ArgumentNullException.ThrowIfNull(result);
        this.action = action;
        this.area = area;
        this.result = result;
        this.isPresentation = isPresentation;
    }

    /// <summary>
    /// Gets the stable identifier of the executed action.
    /// </summary>
    public string action { get; }

    /// <summary>
    /// Gets the explicit routing area of the request.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the independently readable successful result.
    /// </summary>
    public EditorActionResult result { get; }

    /// <summary>
    /// Gets whether an in-process interaction or shortcut requested presentation feedback.
    /// This is a presentation hint, not a permission or client identity.
    /// </summary>
    public bool isPresentation { get; }
}
