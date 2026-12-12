using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Extensibility.Types;

namespace Inno.Animation;

/// <summary>
/// Owns the motions, parameters and state graph of one engine animation document.
/// </summary>
[StableTypeID("6b7ccb1c-8b24-493a-994f-6020bf8949ea")]
public sealed class AnimationAsset : AssetObject
{
    /// <summary>
    /// Gets the source extension for an animation document.
    /// </summary>
    public const string SOURCE_EXTENSION = ".ianimation";

    /// <summary>
    /// Gets or sets the initial state ID, or an empty ID for an empty graph.
    /// </summary>
    [SerializableProperty]
    public Guid defaultState { get; set; }

    /// <summary>
    /// Gets or sets the embedded motions available to the state graph.
    /// </summary>
    [SerializableProperty]
    public AnimationMotion[] motions { get; set; } = [];

    /// <summary>
    /// Gets or sets the unordered set of uniquely named parameters used by transitions and blend trees.
    /// </summary>
    [SerializableProperty]
    public HashSet<AnimationParameter> parameters { get; set; } = [];

    /// <summary>
    /// Gets or sets the authored states and their graph positions.
    /// </summary>
    [SerializableProperty]
    public AnimationState[] states { get; set; } = [];

    /// <summary>
    /// Gets or sets the authored transitions, in evaluation order.
    /// </summary>
    [SerializableProperty]
    public AnimationTransition[] transitions { get; set; } = [];

    /// <summary>
    /// Gets or sets the embedded one-dimensional blend trees.
    /// </summary>
    [SerializableProperty]
    public AnimationBlendTree[] blendTrees { get; set; } = [];

    /// <summary>
    /// Finds an embedded motion by its stable ID.
    /// </summary>
    /// <param name="id">
    /// The motion identity to find.
    /// </param>
    /// <param name="motion">
    /// Receives the authored motion when present.
    /// </param>
    /// <returns>
    /// Whether the motion exists.
    /// </returns>
    public bool TryGetMotion(
        Guid id,
        [NotNullWhen(true)] out AnimationMotion? motion
    ) {
        foreach (AnimationMotion candidate in motions)
        {
            if (candidate.id == id)
            {
                motion = candidate;
                return true;
            }
        }
        motion = null;
        return false;
    }

    /// <summary>
    /// Finds a blend tree by its stable ID.
    /// </summary>
    /// <param name="id">
    /// The blend tree identity to find.
    /// </param>
    /// <returns>
    /// The blend tree, or null if it is absent.
    /// </returns>
    public AnimationBlendTree? FindBlendTree(Guid id)
    {
        foreach (AnimationBlendTree tree in blendTrees)
        {
            if (tree.id == id)
            {
                return tree;
            }
        }
        return null;
    }

    /// <summary>
    /// Finds a state by its stable ID.
    /// </summary>
    /// <param name="id">
    /// The state identity to find.
    /// </param>
    /// <param name="state">
    /// Receives the authored state when present.
    /// </param>
    /// <returns>
    /// Whether the state exists.
    /// </returns>
    public bool TryGetState(
        Guid id,
        out AnimationState state
    ) {
        foreach (AnimationState candidate in states)
        {
            if (candidate.id == id)
            {
                state = candidate;
                return true;
            }
        }
        state = default;
        return false;
    }

    /// <summary>
    /// Validates all identities, links and motion data before publication.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The document contains incomplete, invalid or dangling records.
    /// </exception>
    public void Validate()
    {
        HashSet<Guid> motionIDs = CollectIDs(motions, static motion => motion.id);
        HashSet<Guid> treeIDs = CollectIDs(blendTrees, static tree => tree.id);
        HashSet<Guid> stateIDs = CollectIDs(states, static state => state.id);
        _ = CollectIDs(parameters, static parameter => parameter.id);
        _ = CollectIDs(transitions, static transition => transition.id);
        if (motionIDs.Overlaps(treeIDs)
            || (stateIDs.Count == 0 ? defaultState != Guid.Empty : !stateIDs.Contains(defaultState))
        ) {
            throw new InvalidOperationException("The animation has a duplicate motion or an invalid default state.");
        }

        foreach (AnimationMotion motion in motions)
        {
            motion.Validate();
        }
        var parameterKinds = new Dictionary<Guid, bool>(parameters.Count);
        var parameterNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (AnimationParameter parameter in parameters)
        {
            if (parameter.isFloat && parameter.isTrigger)
            {
                throw new InvalidOperationException("An animation trigger must be a Boolean parameter.");
            }
            if (string.IsNullOrWhiteSpace(parameter.name) || !parameterNames.Add(parameter.name))
            {
                throw new InvalidOperationException("Animation parameter names must be nonempty and unique.");
            }
            if (!float.IsFinite(parameter.defaultFloat))
            {
                throw new InvalidOperationException("Animation parameter values must be finite.");
            }
            parameterKinds.Add(parameter.id, parameter.isFloat);
        }
        foreach (AnimationBlendTree tree in blendTrees)
        {
            tree.Validate(motionIDs, parameterKinds);
        }
        foreach (AnimationState state in states)
        {
            if (!float.IsFinite(state.x) || !float.IsFinite(state.y) || !float.IsFinite(state.speed) || state.speed < 0f
                || (state.motionID != Guid.Empty && !motionIDs.Contains(state.motionID) && !treeIDs.Contains(state.motionID))
            ) {
                throw new InvalidOperationException("An animation state has an invalid position, speed or motion.");
            }
        }
        foreach (AnimationTransition transition in transitions)
        {
            transition.Validate(stateIDs, parameterKinds);
        }
    }

    private static HashSet<Guid> CollectIDs<T>(
        IEnumerable<T>? items,
        Func<T, Guid> getID
    ) {
        var ids = new HashSet<Guid>();
        foreach (T item in items ?? throw new InvalidOperationException("Animation collections cannot be null."))
        {
            Guid id = item is null ? Guid.Empty : getID(item);
            if (id == Guid.Empty || !ids.Add(id))
            {
                throw new InvalidOperationException("Animation records must have distinct, non-empty identities.");
            }
        }
        return ids;
    }
}
