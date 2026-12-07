using System;
using Inno.Core.Settings;
using Inno.Runtime;

using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Settings;

internal sealed class GamePresentationSetting
{
    internal void Draw(GamePresentationSettings setting)
    {
        bool preserve = setting.preserveAspectRatio;
        if (Gui.Checkbox("Preserve Aspect Ratio", ref preserve))
        {
            setting.preserveAspectRatio = preserve;
        }
        int width = Math.Max(1, setting.referenceWidth);
        int height = Math.Max(1, setting.referenceHeight);
        Gui.BeginDisabled(!preserve);
        try
        {
            if (Gui.InputInt("Reference Width", ref width, 1, 100, 0))
            {
                setting.referenceWidth = Math.Max(1, width);
            }
            if (Gui.InputInt("Reference Height", ref height, 1, 100, 0))
            {
                setting.referenceHeight = Math.Max(1, height);
            }
        }
        finally
        {
            Gui.EndDisabled();
        }
    }
}
