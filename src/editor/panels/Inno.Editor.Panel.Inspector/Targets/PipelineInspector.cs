using System;
using System.IO;
using Inno.Core.Execution;
using Inno.Core.Serialization;
using Inno.Editor.Assets;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering.Assets;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using ImGuiApi = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Inspector;

internal static class PipelineInspector
{
    internal static void DrawHeader(
        InspectionDrawContext context,
        PipelineDocuments documents,
        Guid id
    ) {
        AssetDraftDocuments<RenderPipelineAsset>.Draft draft = documents.drafts.GetDraft(id);
        ImGuiApi.BeginDisabled(draft.readOnly);
        try
        {
            if (ImGuiApi.Button("Save"))
            {
                EditorUI.current.widgets.CommitEdits();
                EditorActionRequest request = context.interactions.CreateRequest(
                    EditorDocumentActionIDs.C_SAVE,
                    draft.documentID
                );
                _ = context.interactions.Execute(request);
            }
            ImGuiApi.SameLine(0f, -1f);
            if (ImGuiApi.Button("Revert"))
            {
                EditorUI.current.widgets.CommitEdits();
                EditorActionRequest request = context.interactions.CreateRequest(
                    EditorDocumentActionIDs.C_REVERT,
                    new[] { draft.documentID }
                );
                _ = context.interactions.Execute(request);
            }
        }
        finally
        {
            ImGuiApi.EndDisabled();
        }
    }

    internal static void Draw(
        InspectionDrawContext context,
        PipelineDocuments documents,
        Guid id
    ) {
        AssetDraftDocuments<RenderPipelineAsset>.Draft draft = documents.drafts.GetDraft(id);
        RenderPipelineAsset pipeline = documents.Read(id);
        var edits = new DraftEdits(context.interactions, documents, id, pipeline);
        ImGuiApi.PushID(id.ToString("N"));
        try
        {
            if (EditorUI.current.widgets.SectionHeader(
                "Render Pipeline",
                "This source is the configuration authority. Unsaved settings do not change Scene, Game or Player content."
            )) {
                EditorUI.current.widgets.Hint(
                    draft.isDirty ? "Unsaved changes 路 rendering unchanged" : "Saved 路 import and activation are separate"
                );
                if (draft.error.Length != 0)
                {
                    EditorUI.current.widgets.Hint(draft.error);
                }
                if (draft.readOnly)
                {
                    EditorUI.current.widgets.Hint("Installed Pipeline 路 copy into the project to edit");
                }
                EditorUI.current.widgets.Hint("Pipeline: " + pipeline.pipelineTypeId);
                DrawSettings("pipeline.settings", pipeline.pipelineState, value => pipeline.pipelineState = value);
            }

            bool featuresOpen = EditorUI.current.widgets.SectionHeader(
                "Features",
                "Ordered extension settings belong to this Pipeline. Each enabled feature participates in its render graph."
            );
            RenderFeatureConfiguration[] features = pipeline.features;
            for (int index = 0; featuresOpen && index < features.Length; index++)
            {
                int slot = index;
                ImGuiApi.PushID(slot);
                try
                {
                    RenderFeatureConfiguration feature = features[slot];
                    context.properties.DrawValue(
                        context.editorContext,
                        draft,
                        "pipeline.features."
                        + slot
                        + ".enabled",
                        feature.featureTypeId,
                        typeof(bool),
                        () => features[slot].enabled,
                        value =>
                    {
                        features[slot].enabled = (bool)value!;
                        pipeline.features = features;
                    },
                        edits,
                        draft.readOnly
                    );
                    DrawSettings("pipeline.features." + slot, feature.state, value =>
                    {
                        features[slot].state = value;
                        pipeline.features = features;
                    });
                    ImGuiApi.BeginDisabled(draft.readOnly);
                    try
                    {
                        if (slot > 0 && ImGuiApi.SmallButton("Move Up"))
                        {
                            (features[slot - 1], features[slot]) = (features[slot], features[slot - 1]);
                            pipeline.features = features;
                            edits.Submit();
                            break;
                        }

                        if (slot + 1 < features.Length)
                        {
                            if (slot > 0)
                            {
                                ImGuiApi.SameLine(0f, -1f);
                            }
                            if (ImGuiApi.SmallButton("Move Down"))
                            {
                                (features[slot + 1], features[slot]) = (features[slot], features[slot + 1]);
                                pipeline.features = features;
                                edits.Submit();
                                break;
                            }
                        }
                    }
                    finally
                    {
                        ImGuiApi.EndDisabled();
                    }
                }
                finally
                {
                    ImGuiApi.PopID();
                }
            }

            if (featuresOpen && features.Length == 0)
            {
                EditorUI.current.widgets.Hint("No additional features");
            }
        }
        finally
        {
            ImGuiApi.PopID();
        }

        void DrawSettings(
            string path,
            SerializedRenderExtensionState state,
            Action<SerializedRenderExtensionState> assign
        ) {
            try
            {
                ISerializable? settings = documents.RestoreSettings(state);
                if (settings is null)
                {
                    EditorUI.current.widgets.Hint("No typed settings");
                    return;
                }

                var settingsEdits = new SettingsEdits(
                    edits,
                    () => assign(new SerializedRenderExtensionState(documents.assets.CaptureProperties(settings)))
                );
                foreach (SerializedProperty property in documents.serialization.GetProperties(settings))
                {
                    context.properties.DrawDraftProperty(
                        context.editorContext,
                        draft,
                        settings,
                        path,
                        property,
                        settingsEdits,
                        draft.readOnly
                    );
                }
            }
            catch (Exception error) when ((error is IOException
                                           or UnauthorizedAccessException
                                           or InvalidOperationException
                                           or ArgumentException
                                           or FormatException)
                                          && RetirementPendingException.Find(error) is null)
            {
                EditorUI.current.widgets.Hint(
                    "Settings unavailable 路 " + state.stableTypeId + " 路 " + error.Message + " 路 Stored properties and dependencies are retained."
                );
            }
        }
    }

    private sealed class DraftEdits(
        IEditorActions actions,
        PipelineDocuments documents,
        Guid id,
        RenderPipelineAsset pipeline
    ) : IInspectionPropertyEditService
    {
        private Guid m_revision = documents.GetRevision(id);

        /// <summary>
        /// Submits copied candidates through the shared action and advances the observed draft revisions only after success.
        /// </summary>
        public void Submit()
        {
            var edit = new AssetDraftEdit
            {
                entries = [documents.CaptureAssignment(id, pipeline, m_revision)]
            };
            EditorActionRequest request = actions.CreateRequest(PipelineActionIDs.C_EDIT_DRAFT, edit);
            EditorActionResult result = EditorUI.current.widgets.ExecuteEdit(actions, request);
            if (!result.succeeded)
            {
                throw new InvalidOperationException(result.message);
            }
            m_revision = documents.GetRevision(id);
        }

        /// <inheritdoc/>
        public object? CreateDraft(
            object owner,
            string propertyName,
            object? value
        ) => value;

        /// <inheritdoc/>
        public bool ChangeProperty(
            object owner,
            string propertyName,
            object? value,
            string historyName,
            string? mergeKey,
            string? componentName
        ) {
            Submit();
            return true;
        }
    }

    private sealed class SettingsEdits(
        DraftEdits edits,
        Action capture
    ) : IInspectionPropertyEditService
    {
        /// <inheritdoc/>
        public object? CreateDraft(
            object owner,
            string propertyName,
            object? value
        ) => value;

        /// <inheritdoc/>
        public bool ChangeProperty(
            object owner,
            string propertyName,
            object? value,
            string historyName,
            string? mergeKey,
            string? componentName
        ) {
            capture();
            return edits.ChangeProperty(owner, propertyName, value, historyName, mergeKey, componentName);
        }
    }
}
