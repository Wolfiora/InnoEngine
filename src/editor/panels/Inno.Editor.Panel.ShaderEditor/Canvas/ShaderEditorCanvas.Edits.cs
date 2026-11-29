using System;
using Inno.Core.Graphs;
using Inno.Editor.Interactions;
using Inno.Rendering.Shaders;

using EditorUI = Inno.Editor.ImGui.EditorUISession;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorCanvas
{
    private T Read<T>(
        GraphNodeRecord node,
        string key,
        T value
    ) => ShaderGraphDocument.Read(node, key, value, owner.serialization, owner.context);

    private void Set<T>(
        GraphNodeRecord node,
        string key,
        T value,
        bool continuous = false
    ) => SetEncoded(
        node,
        key,
        ShaderGraphDocument.Encode(value, owner.serialization, owner.context),
        continuous ? draft.valueGesture : null
    );

    private void SetValues(
        GraphNodeRecord node,
        string name,
        params (string key, GraphSerializedValue value)[] values
    ) {
        GraphDocument candidate = controller.document.Clone();
        GraphNodeRecord[] targets = m_inspectionNodes is { Length: > 1 } selected ? selected : [node];
        foreach (GraphNodeRecord target in targets)
        {
            GraphNodeRecord replacement = candidate.FindNode(target.id)!;
            foreach ((string key, GraphSerializedValue value) in values)
            {
                replacement.SetValue(key, value.Clone());
            }
        }
        Apply(candidate, name);
    }

    private void SetEncoded(
        GraphNodeRecord node,
        string key,
        GraphSerializedValue value,
        string? mergeKey
    ) {
        if (m_inspectionNodes is { Length: > 1 } selected)
        {
            GraphDocument candidate = controller.document.Clone();
            foreach (GraphNodeRecord target in selected)
            {
                if (key == "settings" && target.definitionID == "inno.shader.stage-input")
                {
                    candidate = ShaderGraphBindings.ChangeInput(
                        candidate,
                        target.id,
                        ShaderGraphDocument.Decode<ShaderGraphInputSettings>(value, owner.serialization, owner.context),
                        owner.serialization,
                        owner.context
                    );
                }
                else
                {
                    candidate.FindNode(target.id)!.SetValue(key, value.Clone());
                }
            }

            Apply(candidate, "Edit Shader Nodes", mergeKey);
        }
        else if (key == "settings" && node.definitionID == "inno.shader.stage-input")
        {
            Apply(
                ShaderGraphBindings.ChangeInput(
                    controller.document,
                    node.id,
                    ShaderGraphDocument.Decode<ShaderGraphInputSettings>(value, owner.serialization, owner.context),
                    owner.serialization,
                    owner.context
                ),
                "Edit Shader Input",
                mergeKey
            );
        }
        else
        {
            GraphDocument candidate = controller.document.Clone();
            candidate.FindNode(node.id)!.SetValue(key, value.Clone());
            Apply(candidate, "Edit Shader Node", mergeKey);
        }
    }

    private void Apply(
        GraphDocument candidate,
        string name,
        string? mergeKey = null
    ) {
        if (mergeKey is not null && EditorUI.current.widgets.editMergeKey is null)
        {
            EditorUI.current.widgets.BeginPropertyEdit(owner.interactions, GesturePath(), name);
        }
        EditorActionRequest request = owner.CreateEditRequest(draft, controller, candidate, name);
        EditorActionResult result = EditorUI.current.widgets.ExecuteEdit(owner.interactions, request);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
        m_snapshot = null;
    }

    private string GesturePath() => "shader:" + draft.source.id.ToString("N") + ":" + draft.valueGesture;

    private void BeginCanvasEdit(string name)
    {
        EditorUI.current.widgets.CommitEdits();
        owner.BeginCanvasEdit(draft, name);
        m_snapshot = null;
    }

    private void SetStage(GraphNodeRecord? node)
    {
        if (node is null)
        {
            return;
        }
        string stage = node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID ? node.id.value : Read(node, "stage", string.Empty);
        if (stage.Length != 0)
        {
            draft.activeStage = new(stage);
        }
    }
}
