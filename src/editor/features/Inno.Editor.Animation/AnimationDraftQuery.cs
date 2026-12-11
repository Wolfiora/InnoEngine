using System;
using Inno.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorQuery("animation/draft", description = "Reads an open Animation draft and its current revision.")]
internal sealed class AnimationDraftQuery(AnimationDocuments documents) : EditorQuery<Guid, AnimationEdit>
{
    /// <inheritdoc/>
    protected override AnimationEdit Capture(EditorQueryContext<Guid> context)
    {
        Guid assetID = context.argument;
        if (!documents.IsOpen(assetID))
        {
            throw new ArgumentException("Open the Animation document before querying its draft.");
        }
        AnimationAsset animation = documents.Read(assetID);
        return new AnimationEdit
        {
            assetID = assetID,
            revision = documents.GetRevision(assetID),
            defaultState = animation.defaultState,
            motions = animation.motions,
            states = animation.states,
            transitions = animation.transitions,
            parameters = animation.parameters,
            blendTrees = animation.blendTrees
        };
    }
}
