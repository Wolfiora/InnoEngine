using System.Collections.Generic;
using System.Threading.Tasks;
using Inno.Editor.Interactions;

namespace Inno.Editor.Scene;

/// <summary>
/// Routes an exact scene target through the shared action result and availability contracts.
/// </summary>
/// <typeparam name="TArgument">
/// The detached edit argument.
/// </typeparam>
/// <param name="queries">
/// The current scene projection reader.
/// </param>
public abstract class SceneEditAction<TArgument>(SceneQueries queries) : EditorAction<EditorObjectReference, TArgument>
{
    private readonly SceneEditActionOutcome m_outcome = new();

    /// <summary>
    /// Resolves an exact scene reference in the presented world.
    /// </summary>
    /// <param name="target">
    /// The original target reference.
    /// </param>
    /// <returns>
    /// The target snapshot, or null if it is no longer available.
    /// </returns>
    protected SceneObjectSnapshot? Find(EditorObjectReference target) => queries.FindHierarchyTarget(target);

    /// <summary>
    /// Converts a local scene edit preflight to action availability.
    /// </summary>
    /// <param name="failure">
    /// The rejection, or null when available.
    /// </param>
    /// <returns>
    /// The action availability.
    /// </returns>
    protected EditorActionAvailability Availability(SceneEditResult? failure) => m_outcome.Availability(failure);

    /// <summary>
    /// Converts the confirmed edit to an action result, without blocking on an outstanding owner.
    /// </summary>
    /// <param name="edit">
    /// The authoritative edit outcome.
    /// </param>
    /// <param name="targets">
    /// The exact references to return on success, or null to use the created references.
    /// </param>
    /// <returns>
    /// The final result, or a pending result with its completion.
    /// </returns>
    protected EditorActionResult Complete(
        ValueTask<SceneEditResult> edit,
        EditorObjectReference[]? targets = null
    ) => m_outcome.Complete(edit, targets);

    internal SceneObjectSnapshot[]? FindTargets(IReadOnlyList<object> targets) => queries.FindActionTargets(targets);
}
