using Inno.Editor.ImGui;
using Inno.Editor.ImGui.ImGuiWidget;
using Inno.Editor.Settings;
using Inno.Editor.SettingsEditing;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Settings;

internal static class ImGuiEditorSettings
{
    internal static void Draw(
        EditorSetting definition,
        EditorSettingObject setting
    ) {
        switch (definition)
        {
            case VerticalSyncSetting:
                bool sync = VerticalSyncSetting.Get(setting);
                if (Gui.Checkbox("##vsync", ref sync))
                {
                    VerticalSyncSetting.Set(setting, sync);
                }
                break;
            case MaximumFrameRateSetting:
                int rate = MaximumFrameRateSetting.Get(setting);
                if (Gui.InputInt("##maximum_fps", ref rate, 1, 100, 0))
                {
                    MaximumFrameRateSetting.Set(setting, rate);
                }
                if (rate == 0)
                {
                    EditorUI.current.widgets.ColoredText(EditorPalette.textDisabled, "Unlimited");
                }
                break;
            case ClearConsoleOnPlaySetting:
                bool clear = ClearConsoleOnPlaySetting.Get(setting);
                if (Gui.Checkbox("Clear ordinary logs when entering Play Mode", ref clear))
                {
                    ClearConsoleOnPlaySetting.Set(setting, clear);
                }
                break;
            default:
                _ = definition.Draw(setting);
                break;
        }
    }
}
