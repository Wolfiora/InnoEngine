using System;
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
            candidate.parameters = edit.parameters ?? candidate.parameters;
            candidate.blendTrees = edit.blendTrees ?? candidate.blendTrees;
            return documents.Apply(edit.assetID, edit.revision, candidate, context.cancellationToken);
        }
        catch (Exception error) when (AnimationDocuments.IsRecoverable(error))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, error.Message);
        }
    }
}
