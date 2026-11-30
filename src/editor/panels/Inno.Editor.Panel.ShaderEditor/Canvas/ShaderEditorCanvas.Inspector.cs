using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Graphs;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Editor.Shaders.ImGui;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using ImGuiApi = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorCanvas
{
    internal void DrawInspector(
        InspectionDrawContext inspection,
        IReadOnlyList<GraphNodeID> selected
    ) {
        m_inspection = inspection;
        try
        {
            DrawInspectorContents(selected);
        }
        finally
        {
            EditorUI.current.widgets.CompletePropertyEdit(GesturePath());
            m_inspection = null;
        }
    }

    private void SynchronizeInspection()
    {
        if (canvas.selectedNodes.SequenceEqual(draft.inspectedNodes))
        {
            return;
        }
        draft.inspectedNodes = canvas.selectedNodes.ToArray();
        draft.inspectionSelection = new ShaderInspectionSelection(draft.source.id, draft.inspectedNodes);
        _ = owner.interactions.For("editor/global", draft.inspectionSelection).Select();
    }

    private void DrawInspectorContents(IReadOnlyList<GraphNodeID> selected)
    {
        RefreshPorts();
        bool graphNode = ShaderGraphNodes.IsNodeGraph(controller.document);
        if (!graphNode)
        {
            if (EditorUI.current.widgets.SectionHeader(
                "Preview",
                "The preview uses the current draft without publishing it to Scene or Game views."
            )) {
                EditorShaderDraftCompilationSnapshot? preview = owner.Preview(draft);
                if (preview is null)
                {
                    EditorUI.current.widgets.Hint("Run Check to build a preview for the current draft.");
                }
                else if (preview.state == EditorShaderCompilationState.Failed)
                {
                    EditorUI.current.widgets.Hint("Shader check failed. See Console.");
                }
                else if (preview.state == EditorShaderCompilationState.Succeeded
                         && preview.artifact is not null
                         && owner.interactions.TryGetModule<ShaderPreviews>(out ShaderPreviews? images)
                         && images is not null
                ) {
                    ShaderAsset shader = owner.assets.Load<ShaderAsset>(draft.source.path);
                    images.Draw(
                        draft.source.id,
                        new MaterialAsset { shader = shader },
                        preview,
                        MathF.Max(1f, MathF.Min(256f, ImGuiApi.GetContentRegionAvailable().X))
                    );
                }
            }
        }
        else
        {
            if (EditorUI.current.widgets.SectionHeader(
                "Graph Node",
                "Function Inputs and Function Outputs independently define the reusable typed interface. Check validates the interface; callers validate the inlined computation."
            )) {
                try
                {
                    ShaderGraphNodeInterface nodeInterface = ShaderGraphNodes.ReadInterface(
                        controller.document,
                        owner.serialization,
                        owner.context
                    );
                    InspectorRow(
                        "graph-node.summary",
                        "Interface",
                        () => EditorUI.current.widgets.WrappedText(
                            $"{nodeInterface.inputs.Length} input(s) · {nodeInterface.outputs.Length} output(s) · {nodeInterface.kind}"
                        )
                    );
                }
                catch (Exception failure) when (failure is InvalidOperationException
                                                or ArgumentException
                                                or FormatException
                                                or NotSupportedException)
                {
                    EditorUI.current.widgets.Hint(failure.Message);
                }
            }
        }

        if (selected.Count == 0)
        {
            if (EditorUI.current.widgets.SectionHeader(
                graphNode ? "Node Definition" : "Shader",
                graphNode ? "Select Function Inputs or Function Outputs to edit this reusable node's public interface." : "Target and public interface belong to this Shader, not to any Material override."
            )) {
                if (!graphNode)
                {
                    DrawTarget();
                }
                if (controller.document.metadata.ContainsKey(ShaderGraphDocument.C_DEFINITION_KEY))
                {
                    ShaderDefinition definition = ShaderGraphDocument.ReadDefinition(
                        controller.document,
                        owner.serialization,
                        owner.context
                    );
                    foreach (ShaderPropertyDefinition property in definition.properties)
                    {
                        InspectorRow(
                            "definition." + property.id.value,
                            property.displayName,
                            () => EditorUI.current.widgets.WrappedText(property.type + " · " + property.bindingOwner)
                        );
                    }
                }

                owner.RefreshCompilation(draft);
                InspectorRow("compilation", "Compilation", () => EditorUI.current.widgets.WrappedText(draft.compilationStatus));
            }

            return;
        }

        GraphNodeRecord[] nodes = selected.Select(controller.document.FindNode).OfType<GraphNodeRecord>().ToArray();
        if (nodes.Length != selected.Count)
        {
            EditorUI.current.widgets.Hint("Some selected nodes are unavailable. Stable identities are retained.");
        }
        if (nodes.Length == 0)
        {
            return;
        }
        if (nodes.Any(node => node.definitionID != nodes[0].definitionID))
        {
            EditorUI.current.widgets.Hint("Select nodes of the same kind to edit common settings.");
            return;
        }

        m_inspectionNodes = nodes;
        ImGuiApi.PushID(draft.source.id.ToString("N"));
        ImGuiApi.PushID(nodes[0].id.value);
        ImGuiApi.BeginDisabled(draft.source.readOnly);
        try
        {
            if (EditorUI.current.widgets.SectionHeader(
                Title(nodes[0]),
                "Inputs, defaults and output configuration are edited here. Changes remain in the Shader draft until Save."
            )) {
                if (nodes.Length > 1)
                {
                    EditorUI.current.widgets.Hint("Editing " + nodes.Length + " nodes · differing values are replaced together");
                }
                Controls(nodes[0]);
            }

            ShaderNodePort[] inputs = draft.ports[nodes[0].id].Where(port => port.direction == GraphPortDirection.Input).ToArray();
            if (inputs.Length != 0
                && EditorUI.current.widgets.SectionHeader(
                    "Inputs",
                    "Connected inputs show their source. Optional inputs use an automatic zero; required inputs must be connected in the graph."
                )
            ) {
                foreach (ShaderNodePort port in inputs)
                {
                    DrawInputDefault(nodes[0], port);
                }
            }
        }
        finally
        {
            ImGuiApi.EndDisabled();
            ImGuiApi.PopID();
            ImGuiApi.PopID();
            m_inspectionNodes = null;
        }
    }
}
