using System;
using System.Linq;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Rendering.Assets;
using Inno.Rendering.Runtime;

namespace Inno.Editor.Rendering;

[EditorInspector(typeof(RenderPipelineAsset))]
internal sealed class PipelineInspector(TypeCatalog types) : EditorInspector
{
    /// <inheritdoc/>
    protected override void BuildContent(
        EditorPanelContent content,
        EditorInspectorTarget target,
        EditorContext context
    ) {
        PipelineDocuments documents = context.modules.Get<PipelineDocuments>();
        if (target.assetPath is not { } path)
        {
            return;
        }
        if (target.isReadOnly)
        {
            content.AddLabel("Pipeline: " + documents.assets.Load<RenderPipelineAsset>(path).pipelineTypeId);
            return;
        }

        AssetDraftDocuments<RenderPipelineAsset>.Draft draft = documents.drafts.GetDraft(target.assetID);
        RenderPipelineAsset candidate = documents.Read(target.assetID);
        Guid revision = draft.revision;
        content.AddLabel(string.IsNullOrEmpty(candidate.pipelineTypeId) ? "Pipeline: Unassigned" : "Pipeline: " + candidate.pipelineTypeId);
        if (draft.error.Length > 0)
        {
            content.AddLabel(draft.error);
        }

        TypeCacheSnapshot snapshot = types.current;
        foreach (TypeRef type in snapshot.GetTypesWithAttribute<RenderPipelineExtensionAttribute>())
        {
            string id = snapshot.GetAttribute<RenderPipelineExtensionAttribute>(type, inherit: false)!.id;
            if (id != candidate.pipelineTypeId)
            {
                string label = candidate.pipelineState.stableTypeId == Guid.Empty
                               ? "Use " + id
                               : "Use " + id + " and reset pipeline settings";
                content.AddButton(label, () => Edit(asset =>
                {
                    asset.pipelineTypeId = id;
                    asset.pipelineState = new SerializedRenderExtensionState();
                }));
            }
        }

        RenderFeatureConfiguration[] features = candidate.features;
        for (int index = 0; index < features.Length; index++)
        {
            int featureIndex = index;
            RenderFeatureConfiguration feature = features[index];
            string label = (feature.enabled ? "Disable " : "Enable ") + feature.featureTypeId;
            content.AddButton(label, () => Edit(asset => asset.features[featureIndex].enabled = !feature.enabled));
            if (index > 0)
            {
                content.AddButton("Move " + feature.featureTypeId + " up", () => Edit(asset =>
                {
                    RenderFeatureConfiguration[] entries = asset.features;
                    (entries[featureIndex - 1], entries[featureIndex]) = (entries[featureIndex], entries[featureIndex - 1]);
                }));
            }
            content.AddButton("Remove " + feature.featureTypeId, () => Edit(asset =>
                asset.SetFeatures(
                    asset.features.Where((
                        _,
                        slot
                    ) => slot != featureIndex)
                )));
        }
        if (!string.IsNullOrWhiteSpace(candidate.pipelineTypeId))
        {
            foreach (TypeRef type in snapshot.GetTypesWithAttribute<RenderFeatureExtensionAttribute>())
            {
                string id = snapshot.GetAttribute<RenderFeatureExtensionAttribute>(type, inherit: false)!.id;
                if (features.All(feature => feature.featureTypeId != id))
                {
                    content.AddButton("Add " + id, () => Edit(asset =>
                        asset.SetFeatures([.. asset.features, new RenderFeatureConfiguration(id)])));
                }
            }
        }

        void Edit(Action<RenderPipelineAsset> change)
        {
            change(candidate);
            var edit = new AssetDraftEdit { entries = [documents.CaptureAssignment(target.assetID, candidate, revision)] };
            _ = context.actions.Execute(context.actions.CreateRequest(PipelineActionIDs.EDIT_DRAFT, edit));
        }
    }
}
