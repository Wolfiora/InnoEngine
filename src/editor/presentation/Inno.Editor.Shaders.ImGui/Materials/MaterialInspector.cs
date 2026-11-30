using System;
using System.Linq;
using System.Numerics;
using Inno.Assets.Pipeline;
using Inno.Editor.Assets;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Rendering;
using Inno.Rendering.Assets;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Shaders.ImGui;

internal static class MaterialInspector
{
    internal static void DrawHeader(
        InspectionDrawContext context,
        MaterialDocuments documents,
        AssetDraftDocuments<MaterialAsset>.Draft draft
    ) => EditorUI.current.widgets.Disabled(draft.readOnly, () =>
    {
        if (Gui.Button("Save"))
        {
            EditorUI.current.widgets.CommitEdits();
            EditorActionRequest request = context.interactions.CreateRequest(
                EditorDocumentActionIDs.C_SAVE,
                draft.documentID
            );
            _ = context.interactions.Execute(request);
        }
        Gui.SameLine(0f, -1f);
        if (Gui.Button("Revert"))
        {
            EditorUI.current.widgets.CommitEdits();
            EditorActionRequest request = context.interactions.CreateRequest(
                EditorDocumentActionIDs.C_REVERT,
                new[] { draft.documentID }
            );
            _ = context.interactions.Execute(request);
        }
    });

    internal static void Draw(
        InspectionDrawContext context,
        MaterialDocuments documents,
        AssetDraftDocuments<MaterialAsset>.Draft draft,
        IEditorPreviewService previews
    ) {
        MaterialAsset material = documents.Read(draft.id);
        var edits = new DraftEdits(context.interactions, documents, draft, material);
        Gui.PushID(draft.id.ToString("N"));
        try
        {
            if (EditorUI.current.widgets.SectionHeader("Preview", "Shows an isolated preview of the current Material draft."))
            {
                if (material.shader is null || material.shader.isMissing)
                {
                    EditorUI.current.widgets.Hint("Choose an available Shader to preview this Material.");
                }
                else if (context.interactions.TryGetModule<ShaderPreviews>(out ShaderPreviews? shaderPreviews)
                         && shaderPreviews is not null
                ) {
                    shaderPreviews.DrawMaterial(draft.id, material, MathF.Max(1f, MathF.Min(256f, Gui.GetContentRegionAvailable().X)));
                }
                else
                {
                    EditorUI.current.widgets.Hint("Material preview is unavailable.");
                }
            }

            bool materialOpen = EditorUI.current.widgets.SectionHeader(
                "Material",
                "Edits stay in this draft. Save publishes through normal asset import; Revert reloads the source."
            );
            if (materialOpen)
            {
                EditorUI.current.widgets.Hint(
                    draft.isDirty ? "Unsaved changes · Scene/Game unchanged" : "Saved · compilation and import are separate"
                );
                if (draft.error.Length != 0)
                {
                    EditorUI.current.widgets.Hint(draft.error);
                }
                if (draft.readOnly)
                {
                    EditorUI.current.widgets.Hint("Installed material · copy to the project to edit");
                }
                Draw("shader", "Shader", typeof(ShaderAsset), () => material.shader, value => material.shader = (ShaderAsset? )value);
            }

            ShaderDefinition? definition = material.shader?.definition;
            if (material.shader is null || material.shader.isMissing || definition is null)
            {
                if (materialOpen)
                {
                    EditorUI.current.widgets.Hint(
                        "Choose an available Shader. Existing overrides are retained until its interface can be resolved."
                    );
                }
                return;
            }

            if (materialOpen && Gui.SmallButton("Open Shader Editor"))
            {
                if (context.interactions.For("editor/global", material.shader).Select())
                {
                    context.interactions.For("editor/global").Execute("editor/open-panel", "rendering.shader-editor");
                }
            }

            if (materialOpen)
            {
                Gui.SameLine(0f, -1f);
                if (Gui.SmallButton("Locate Shader")
                    && documents.assets.TryGetFileSystemEntry(material.shader.assetPath, out AssetFileEntry shaderEntry)
                ) {
                    _ = context.interactions.For("editor/global", shaderEntry).Select();
                }
            }

            if (materialOpen && (definition.techniques.Length > 1 || material.techniqueId.isValid))
            {
                if (EditorUI.current.widgets.BeginBoundedCombo(
                    "##technique",
                    material.techniqueId.isValid ? material.techniqueId.value : "Automatic"
                )) {
                    try
                    {
                        if (Gui.Selectable("Automatic", !material.techniqueId.isValid) && !draft.readOnly)
                        {
                            material.techniqueId = default;
                            edits.Submit();
                        }

                        foreach (ShaderTechniqueDefinition technique in definition.techniques)
                        {
                            if (Gui.Selectable(technique.id.value, material.techniqueId == technique.id) && !draft.readOnly)
                            {
                                material.techniqueId = technique.id;
                                edits.Submit();
                            }
                        }
                    }
                    finally
                    {
                        EditorUI.current.widgets.EndBoundedCombo();
                    }
                }
            }

            bool parametersOpen = EditorUI.current.widgets.SectionHeader(
                "Parameters",
                "Inherited values follow Shader defaults. Changing a field creates a Material override; Reset restores inheritance."
            );
            bool groupOpen = parametersOpen;
            string currentGroup = string.Empty;
            int visibleParameters = 0;
            foreach (ShaderPropertyDefinition property in definition.properties.Where(IsEditable))
            {
                ShaderParameterPresentation presentation = documents.Presentation(
                    material.shader,
                    property.id,
                    out string presentationError
                );
                if (presentationError.Length != 0)
                {
                    EditorUI.current.widgets.Hint("Parameter presentation unavailable: " + presentationError);
                }
                if (!presentation.visible)
                {
                    continue;
                }
                visibleParameters++;
                if (presentation.group != currentGroup)
                {
                    currentGroup = presentation.group;
                    groupOpen = EditorUI.current.widgets.SectionHeader(currentGroup.Length == 0 ? "Parameters" : currentGroup);
                }

                if (!groupOpen)
                {
                    continue;
                }
                bool overridden = material.TryGet(property.id, out MaterialValue value);
                if (overridden && !ShaderPropertyInspector.Compatible(property.type, value.kind))
                {
                    continue;
                }
                if (!overridden)
                {
                    value = property.defaultValue;
                }
                Gui.PushID(property.id.value);
                try
                {
                    ShaderPropertyInspector.Draw(
                        context,
                        draft,
                        "material." + property.id.value,
                        property,
                        value,
                        next => material.Set(property.id, next),
                        edits,
                        draft.readOnly,
                        presentation
                    );
                    EditorUI.current.widgets.Hint(overridden ? "Material override" : "Inherited from Shader");
                    if (overridden && !draft.readOnly && Gui.SmallButton("Reset override"))
                    {
                        material.ReplaceProperties(material.properties.Where(entry => entry.id != property.id).ToArray());
                        edits.Submit();
                    }

                    if (value.kind == MaterialValueKind.Texture)
                    {
                        if (value.texture is { isMissing: false } texture
                            && previews.TryGetTexture(texture, out EditorPreviewHandle preview)
                        ) {
                            float width = MathF.Max(1f, MathF.Min(128f, Gui.GetContentRegionAvailable().X));
                            float height = width * preview.pixelHeight / preview.pixelWidth;
                            if (height > 128f)
                            {
                                width *= 128f / height;
                                height = 128f;
                            }

                            previews.Draw(preview, new Vector2(width, height));
                        }
                    }
                }
                finally
                {
                    Gui.PopID();
                }
            }

            if (parametersOpen && visibleParameters == 0 && definition.keywords.Length == 0)
            {
                EditorUI.current.widgets.Hint("No editable parameters.");
            }
            if (parametersOpen && material.properties.Count != 0 && !draft.readOnly && Gui.Button("Reset all overrides"))
            {
                material.ReplaceProperties([]);
                edits.Submit();
            }

            foreach (ShaderKeywordDefinition keyword in parametersOpen ? definition.keywords : [])
            {
                string selected = keyword.options.FirstOrDefault(option => material.keywords.Contains(option)) ?? "None";
                if (!EditorUI.current.widgets.BeginBoundedCombo(keyword.id, selected))
                {
                    continue;
                }
                try
                {
                    if (Gui.Selectable("None", selected == "None"))
                    {
                        SetOption(null);
                    }
                    foreach (string option in keyword.options)
                    {
                        if (Gui.Selectable(option, selected == option))
                        {
                            SetOption(option);
                        }
                    }
                }
                finally
                {
                    EditorUI.current.widgets.EndBoundedCombo();
                }

                void SetOption(string? next)
                {
                    if (draft.readOnly)
                    {
                        return;
                    }
                    foreach (string option in keyword.options)
                    {
                        material.SetKeyword(option, option == next);
                    }
                    edits.Submit();
                }
            }

            MaterialPropertyEntry[] orphaned = material.properties
                .Where(
                    entry => !definition.properties.Any(
                        property => (
                            property.id == entry.id
                            && IsEditable(property)
                            && ShaderPropertyInspector.Compatible(property.type, entry.value.kind)
                        )
                    )
                )
                .ToArray();
            if (orphaned.Length != 0)
            {
                if (EditorUI.current.widgets.SectionHeader(
                    "Unresolved Overrides",
                    "These values were retained after an interface change. Remove them explicitly or restore a compatible Shader before publishing."
                )) {
                    foreach (MaterialPropertyEntry entry in orphaned)
                    {
                        Gui.Text(entry.id.value + " · " + entry.value.kind);
                        if (!draft.readOnly && Gui.SmallButton("Remove##" + entry.id.value))
                        {
                            material.ReplaceProperties(material.properties.Where(value => value.id != entry.id).ToArray());
                            edits.Submit();
                        }
                    }
                }
            }

            ShaderPropertyDefinition[] passBindings = definition.properties.Where(property => !IsEditable(property)).ToArray();
            string[] unknownKeywords = material.keywords
                .Where(value => !definition.keywords.Any(keyword => keyword.options.Contains(value)))
                .ToArray();
            if (unknownKeywords.Length != 0)
            {
                if (EditorUI.current.widgets.SectionHeader(
                    "Unresolved Keywords",
                    "These overrides no longer belong to the Shader interface. They remain until explicitly removed."
                )) {
                    foreach (string keyword in unknownKeywords)
                    {
                        Gui.Text(keyword);
                        if (!draft.readOnly && Gui.SmallButton("Remove##keyword." + keyword))
                        {
                            material.SetKeyword(keyword, false);
                            edits.Submit();
                        }
                    }
                }
            }

            if (passBindings.Length != 0)
            {
                if (EditorUI.current.widgets.SectionHeader(
                    "Pipeline Bindings",
                    "These resources are supplied by the Render Pass, not by this Material."
                )) {
                    foreach (ShaderPropertyDefinition property in passBindings)
                    {
                        EditorUI.current.widgets.Hint(property.displayName + " · " + property.type + " · " + property.bindingOwner);
                    }
                }
            }
        }
        finally
        {
            Gui.PopID();
        }

        void Draw(
            string path,
            string label,
            Type type,
            Func<object?> getter,
            Action<object?> setter
        ) => context.properties.DrawValue(
            context.editorContext,
            draft,
            "material." + path,
            label,
            type,
            getter,
            setter,
            edits,
            draft.readOnly
        );
    }

    private static bool IsEditable(ShaderPropertyDefinition property)
        => property.bindingOwner == ShaderPropertyBindingOwner.Material
           && property.bindingKind is ShaderPropertyBindingKind.Uniform or ShaderPropertyBindingKind.SampledTexture;

    private sealed class DraftEdits(
        IEditorActions actions,
        MaterialDocuments documents,
        AssetDraftDocuments<MaterialAsset>.Draft draft,
        MaterialAsset material
    ) : IInspectionPropertyEditService
    {
        private Guid m_revision = documents.GetRevision(draft.id);

        /// <summary>
        /// Submits copied candidates through the shared action and advances the observed draft revisions only after success.
        /// </summary>
        public void Submit()
        {
            var edit = new AssetDraftEdit
            {
                entries = [documents.CaptureAssignment(draft.id, material, m_revision)]
            };
            EditorActionRequest request = actions.CreateRequest(MaterialActionIDs.C_EDIT_DRAFT, edit);
            EditorActionResult result = EditorUI.current.widgets.ExecuteEdit(actions, request);
            if (!result.succeeded)
            {
                throw new InvalidOperationException(result.message);
            }
            m_revision = documents.GetRevision(draft.id);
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
}
