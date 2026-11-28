using System;
using System.Collections.Generic;
using Inno.Core.Identity;

namespace Inno.Editor.Interactions;

/// <summary>
/// Provides a fluent handle that borrows an optional target for a synchronous interaction request.
/// </summary>
/// <remarks>
/// A target-bearing handle retains that target while it is in use. Do not cache it across frames,
/// asynchronous work, or extension generations. Resolve live identity objects through Core Identity
/// before creating a fresh handle. Focus and deferred routing capture their own identity or weak reference.
/// Target-free handles can be reused within their owning interaction runtime.
/// </remarks>
public readonly struct EditorInteraction
{
    private readonly EditorInteractions m_interactions;
    private readonly IReadOnlyList<object>? m_targets;

    internal EditorInteraction(
        EditorInteractions interactions,
        string area,
        object? target,
        IReadOnlyList<object>? targets = null
    ) {
        ArgumentNullException.ThrowIfNull(interactions);
        m_interactions = interactions;
        ArgumentException.ThrowIfNullOrWhiteSpace(area);
        this.area = area;
        this.target = target;
        m_targets = targets;
    }

    /// <summary>
    /// Gets the stable interaction area.
    /// </summary>
    public string area { get; }

    /// <summary>
    /// Gets the borrowed target without extending its validity or resolving a replacement generation.
    /// </summary>
    public object? target { get; }

    /// <summary>
    /// Gets whether this handle's target is the current editor selection.
    /// </summary>
    public bool isSelected => m_interactions.selection.Contains(target);

    /// <summary>
    /// Marks this area and target as the active keyboard context.
    /// </summary>
    public void Focus() => m_interactions.Focus(area, target);

    /// <summary>
    /// Selects this target, or clears selection when the target is <see langword="null"/>.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the built-in selection action executed; otherwise, <see langword="false"/>.
    /// </returns>
    public bool Select()
        => Execute(target is null ? EditorBuiltInInteractionIDs.C_CLEAR_SELECTION : EditorBuiltInInteractionIDs.C_SELECT).accepted;

    /// <summary>
    /// Queries an action for this area and target.
    /// </summary>
    /// <param name="action">
    /// The stable action name.
    /// </param>
    /// <param name="argument">
    /// An optional action argument.
    /// </param>
    /// <returns>
    /// The current action state.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="action"/> is empty.
    /// </exception>
    public EditorActionState Query(
        string action,
        object? argument = null
    ) => m_interactions.Query(action, area, target, argument, m_targets);

    /// <summary>
    /// Executes an action for this area and target.
    /// </summary>
    /// <param name="action">
    /// The stable action name.
    /// </param>
    /// <param name="argument">
    /// An optional action argument.
    /// </param>
    /// <returns>
    /// The typed outcome, independent of the action's visual presentation.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="action"/> is empty.
    /// </exception>
    public EditorActionResult Execute(
        string action,
        object? argument = null
    ) => m_interactions.Execute(action, area, target, argument, m_targets);

    /// <summary>
    /// Queues an action until the current UI traversal completes.
    /// </summary>
    /// <param name="action">
    /// The stable action name.
    /// </param>
    /// <param name="argument">
    /// An optional action argument.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="action"/> is empty.
    /// </exception>
    public void Enqueue(
        string action,
        object? argument = null
    ) => m_interactions.Enqueue(action, area, target, argument, m_targets);

    /// <summary>
    /// Presents an active action in place of this target's normal content.
    /// </summary>
    /// <param name="action">
    /// The stable action name.
    /// </param>
    /// <param name="argument">
    /// Optional presentation data supplied by the current view.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the action presented content; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="action"/> is empty.
    /// </exception>
    public bool Present(
        string action,
        object? argument = null
    ) => m_interactions.Present(action, area, target, argument);

    /// <summary>
    /// Gets whether an action owns an active multi-frame operation for this target.
    /// </summary>
    /// <param name="action">
    /// The stable action name.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the action is active for this exact target; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="action"/> is empty.
    /// </exception>
    public bool IsActive(string action) => m_interactions.IsActive(action, area, target);

    /// <summary>
    /// Builds the complete contextual menu for this area and target.
    /// </summary>
    /// <returns>
    /// The immutable resolved menu model.
    /// </returns>
    public EditorMenuModel BuildMenu() => m_interactions.BuildMenu(area, target, m_targets);

    /// <summary>
    /// Builds searchable commands from this area's menus and applicable unplaced Actions.
    /// </summary>
    /// <returns>
    /// Current command states and neutral placement arguments; execution revalidates their targets.
    /// </returns>
    public EditorMenuModel BuildCommands() => m_interactions.BuildCommands(area, target, m_targets);

    /// <summary>
    /// Builds the complete compact toolbar for this area and target.
    /// </summary>
    /// <returns>
    /// The immutable resolved toolbar model.
    /// </returns>
    public EditorToolbarModel BuildToolbar() => m_interactions.BuildToolbar(area, target, m_targets);

    /// <summary>
    /// Resolves the shortcut displayed for an action in this area.
    /// </summary>
    /// <param name="action">
    /// The stable action name.
    /// </param>
    /// <param name="gesture">
    /// The resolved gesture when successful.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a compatible shortcut exists; otherwise, <see langword="false"/>.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="action"/> is empty.
    /// </exception>
    public bool TryGetShortcut(
        string action,
        out HotKeyGesture gesture
    ) => m_interactions.TryGetShortcut(action, area, target, out gesture);

    /// <summary>
    /// Gets the currently active drag identity, if its source remains registered.
    /// </summary>
    /// <param name="identity">
    /// The active domain-qualified runtime identity when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when a live drag source exists; otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryGetActiveDragIdentity(out RuntimeIdentity identity) => m_interactions.TryGetActiveDragIdentity(out identity);

    /// <summary>
    /// Begins a managed drag originating from this area.
    /// </summary>
    /// <param name="data">
    /// The managed source data.
    /// </param>
    /// <returns>
    /// The source object's domain-qualified transient identity.
    /// </returns>
    public RuntimeIdentity BeginDrag(EditorDragData data) => m_interactions.BeginDrag(area, data);

    /// <summary>
    /// Queries this handle as a drop target.
    /// </summary>
    /// <param name="identity">
    /// The active domain-qualified runtime identity.
    /// </param>
    /// <param name="placement">
    /// The requested placement relative to the target.
    /// </param>
    /// <returns>
    /// The drop compatibility and visual state.
    /// </returns>
    public EditorDropStatus QueryDrop(
        RuntimeIdentity identity,
        EditorDropPlacement placement = EditorDropPlacement.None
    ) => m_interactions.QueryDrop(identity, area, target, placement);

    /// <summary>
    /// Delivers a managed drop to this target.
    /// </summary>
    /// <param name="identity">
    /// The active domain-qualified runtime identity.
    /// </param>
    /// <param name="placement">
    /// The requested placement relative to the target.
    /// </param>
    /// <returns>
    /// The completed drop result.
    /// </returns>
    public EditorDropResult Drop(
        RuntimeIdentity identity,
        EditorDropPlacement placement = EditorDropPlacement.None
    ) => m_interactions.Drop(identity, area, target, placement);
}
