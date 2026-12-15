using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Scripting.Execution;

namespace Inno.Editor.Scene;

/// <summary>
/// Groups one atomic hierarchy change and its initial values against an exact destination.
/// </summary>
/// <remarks>
/// Build and submit on the Editor thread. Supported shapes are one object with initial values
/// or one ordered move of multiple roots. Empty and mixed batches are refused before mutation.
/// </remarks>
public sealed class SceneEditBatch
{
    /// <summary>
    /// Captures the scene or parent and its observed hierarchy revision.
    /// </summary>
    /// <param name="destination">
    /// A detached destination snapshot from the intended world.
    /// </param>
    public SceneEditBatch(SceneObjectSnapshot destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        this.destination = destination;
    }

    /// <summary>
    /// Adds a creation and returns its batch-local reference for initialization.
    /// </summary>
    /// <returns>
    /// The editable draft. No object exists in the scene until submission succeeds.
    /// </returns>
    public SceneObjectDraft CreateGameObject()
    {
        operationCount++;
        creation = new SceneObjectDraft();
        return creation;
    }

    /// <summary>
    /// Adds an ordered move relative to the captured destination.
    /// </summary>
    /// <param name="targets">
    /// Distinct object snapshots from the destination world. The batch copies the list.
    /// </param>
    /// <param name="placement">
    /// Placement inside the destination or relative to a sibling.
    /// </param>
    /// <param name="index">
    /// Insertion index after removing moving roots. Null appends for inside placement.
    /// </param>
    public void MoveGameObjects(
        IReadOnlyList<SceneObjectSnapshot> targets,
        ScenePlacement placement,
        int? index = null
    ) {
        ArgumentNullException.ThrowIfNull(targets);
        this.targets = targets.Count > ScriptExecutionSceneEdit.TARGET_LIMIT ? [] : targets.ToArray();
        this.placement = placement;
        this.index = index;
        operationCount++;
    }

    internal SceneObjectSnapshot destination { get; }
    internal SceneObjectDraft? creation { get; private set; }
    internal SceneObjectSnapshot[]? targets { get; private set; }
    internal ScenePlacement placement { get; private set; }
    internal int? index { get; private set; }
    internal int operationCount { get; private set; }
}
