using Inno.Core.Graphs;
using Inno.Rendering.Shaders;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using ImGuiApi = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorCanvas
{
    private void DrawTarget()
    {
        string current = ShaderGraphDocument.ReadTarget(controller.document, owner.serialization, owner.context);
        ImGuiApi.BeginDisabled(draft.source.readOnly);
        try
        {
            InspectorRow("target", "Target", () =>
            {
                if (!EditorUI.current.widgets.BeginBoundedCombo("##target", current.Length == 0 ? "Explicit Stages" : current))
                {
                    return;
                }
                try
                {
                    if (ImGuiApi.Selectable("Explicit Stages", current.Length == 0))
                    {
                        Assign(string.Empty);
                    }
                    if (owner.definitions.targets is { } targets)
                    {
                        foreach (string id in targets.ids)
                        {
                            if (ImGuiApi.Selectable(id, current == id))
                            {
                                Assign(id);
                            }
                        }
                    }
                }
                finally
                {
                    EditorUI.current.widgets.EndBoundedCombo();
                }
            });
        }
        finally
        {
            ImGuiApi.EndDisabled();
        }

        void Assign(string id)
        {
            if (id == current)
            {
                return;
            }
            GraphDocument candidate = controller.document.Clone();
            ShaderGraphDocument.SetTarget(candidate, id, owner.serialization, owner.context);
            controller.ReplaceDocument(candidate, "Change Shader Target");
            owner.documents.Observe(draft.source);
        }
    }
}
