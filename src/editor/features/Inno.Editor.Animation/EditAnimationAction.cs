using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorAction("animation/edit", transactional = true, description = "Updates selected sections of an open Animation document.")]
internal sealed class EditAnimationAction(AnimationDocuments documents) : EditorArgumentAction<AnimationEdit>
{
    /// <inheritdoc/>
    protected override EditorActionResult Execute(EditorActionArgumentContext<AnimationEdit> context)
    {
        AnimationEdit edit = context.argument;
        if (!documents.IsOpen(edit.assetID))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "Open the Animation document before editing it.");
        }

        try
        {
            AnimationAsset candidate = documents.Read(edit.assetID);
            candidate.defaultState = edit.defaultState ?? candidate.defaultState;
            candidate.motions = edit.motions ?? candidate.motions;
            candidate.states = edit.states ?? candidate.states;
            candidate.transitions = edit.transitions ?? candidate.transitions;
            candidate.blendTrees = edit.blendTrees ?? candidate.blendTrees;
            if (edit.parameters is { } parameters)
            {
                UpdateParameters(candidate, parameters);
            }
            return documents.Apply(edit.assetID, edit.revision, candidate, context.cancellationToken);
        }
        catch (Exception error) when (AnimationDocuments.IsRecoverable(error))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, error.Message);
        }
    }

    private static void UpdateParameters(
        AnimationAsset candidate,
        AnimationParameter[] parameters
    ) {
        var keys = new HashSet<(bool isFloat, string name)>();
        if (parameters.Any(parameter => string.IsNullOrWhiteSpace(parameter.name) || !keys.Add((parameter.isFloat, parameter.name))))
        {
            throw new InvalidOperationException("Animation parameter keys must be nonempty and unique in each parameter type.");
        }
        HashSet<Guid> remaining = parameters.Select(static parameter => parameter.id).ToHashSet();
        HashSet<Guid> removed = candidate.parameters
            .Select(static parameter => parameter.id)
            .Where(id => !remaining.Contains(id))
            .ToHashSet();
        candidate.parameters = parameters;
        if (removed.Count == 0)
        {
            return;
        }
        candidate.blendTrees = candidate.blendTrees.Select(tree => (
            removed.Contains(tree.parameterID)
            ? new AnimationBlendTree { id = tree.id, name = tree.name, children = tree.children }
            : tree
        )).ToArray();
        candidate.transitions = candidate.transitions.Select(transition =>
        {
            transition.conditions = transition.conditions.Where(condition => !removed.Contains(condition.parameterID)).ToArray();
            return transition;
        }).ToArray();
    }
}
