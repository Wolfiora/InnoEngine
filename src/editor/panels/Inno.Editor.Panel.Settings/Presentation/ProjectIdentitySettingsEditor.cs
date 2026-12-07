using System;
using Inno.Core.Settings;
using Inno.Editor.ImGui;
using Inno.Editor.ImGui.ImGuiWidget;

using EditorImGui = Inno.Editor.ImGui.ImGui;
using EditorUI = Inno.Editor.ImGui.EditorUISession;

namespace Inno.Editor.Panel.Settings;

internal sealed class ProjectIdentitySettingsEditor
{
    private string m_error = string.Empty;

    internal void Draw(ProjectIdentitySettings setting)
    {
        string value = setting.projectId;
        if (EditorImGui.InputText("Project ID", ref value, 129))
        {
            try
            {
                setting.projectId = value;
                m_error = string.Empty;
            }
            catch (ArgumentException exception)
            {
                m_error = exception.Message;
            }
        }

        if (!string.IsNullOrEmpty(m_error))
        {
            EditorUI.current.widgets.ColoredText(EditorPalette.error, m_error);
        }
    }
}
