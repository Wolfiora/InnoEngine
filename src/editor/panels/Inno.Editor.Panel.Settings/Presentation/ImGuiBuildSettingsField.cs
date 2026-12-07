using System;
using Inno.Build;
using Inno.Build.Managed;
using Inno.Editor.SettingsEditing;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using Gui = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.Settings;

internal static class ImGuiBuildSettingsField
{
    private const int C_TEXT_CAPACITY = 4096;

    internal static bool Draw(
        BuildSettingsKey key,
        BuildSettings settings,
        BuildPipeline buildPipeline
    ) => key switch
    {
        BuildSettingsKey.GameProductName => DrawTextValue(settings.gameProductName, value => settings.gameProductName = value),
        BuildSettingsKey.GamePersistentDataPath => DrawTextValue(
            settings.gamePersistentDataPath,
            value => settings.gamePersistentDataPath = value
        ),
        BuildSettingsKey.GameStartupScene => DrawTextValue(settings.gameStartupScene, value => settings.gameStartupScene = value),
        BuildSettingsKey.GameWindowWidth => DrawPositiveInt(settings.gameWindowWidth, value => settings.gameWindowWidth = value),
        BuildSettingsKey.GameWindowHeight => DrawPositiveInt(settings.gameWindowHeight, value => settings.gameWindowHeight = value),
        BuildSettingsKey.GameTarget => DrawTarget(settings, buildPipeline),
        BuildSettingsKey.GameManagedDeployment => DrawManagedDeployment(settings, buildPipeline),
        BuildSettingsKey.GameOutputDirectory => DrawTextValue(settings.gameOutputDirectory, value => settings.gameOutputDirectory = value),
        BuildSettingsKey.PluginDisplayName => DrawTextValue(settings.pluginDisplayName, value => settings.pluginDisplayName = value),
        BuildSettingsKey.PluginOutputPath => DrawTextValue(settings.pluginOutputPath, value => settings.pluginOutputPath = value),
        BuildSettingsKey.IncludePluginDependencies => DrawIncludeDependencies(settings),
        _ => throw new InvalidOperationException($"Unknown Build Settings field '{key}'.")
    };

    private static bool DrawTextValue(
        string value,
        Action<string> apply
    ) {
        Gui.SetNextItemWidth(-1f);
        if (!Gui.InputText("##value", ref value, C_TEXT_CAPACITY))
        {
            return false;
        }
        apply(value);
        return true;
    }

    private static bool DrawPositiveInt(
        int value,
        Action<int> apply
    ) {
        Gui.SetNextItemWidth(-1f);
        if (!Gui.InputInt("##value", ref value, 1, 100, 0))
        {
            return false;
        }
        apply(Math.Max(1, value));
        return true;
    }

    private static bool DrawManagedDeployment(
        BuildSettings settings,
        BuildPipeline buildPipeline
    ) {
        bool changed = false;
        Gui.SetNextItemWidth(-1f);
        if (!EditorUI.current.widgets.BeginBoundedCombo("##value", settings.gameManagedDeployment?.value ?? "Platform default"))
        {
            return false;
        }
        try
        {
            if (Gui.Selectable("Platform default", settings.gameManagedDeployment is null))
            {
                settings.gameManagedDeployment = null;
                changed = true;
            }

            foreach (ManagedDeploymentID deployment in buildPipeline.GetManagedDeployments(settings.gameTarget))
            {
                if (!Gui.Selectable(deployment.value, settings.gameManagedDeployment == deployment))
                {
                    continue;
                }
                settings.gameManagedDeployment = deployment;
                changed = true;
            }
        }
        finally
        {
            EditorUI.current.widgets.EndBoundedCombo();
        }

        return changed;
    }

    private static bool DrawTarget(
        BuildSettings settings,
        BuildPipeline buildPipeline
    ) {
        bool changed = false;
        Gui.SetNextItemWidth(-1f);
        if (!EditorUI.current.widgets.BeginBoundedCombo("##value", GetTargetLabel(settings.gameTarget, buildPipeline)))
        {
            return false;
        }
        try
        {
            foreach (BuildTargetID target in buildPipeline.availableGameTargets)
            {
                changed |= DrawTargetChoice(settings, target, buildPipeline);
            }
        }
        finally
        {
            EditorUI.current.widgets.EndBoundedCombo();
        }

        return changed;
    }

    private static bool DrawIncludeDependencies(BuildSettings settings)
    {
        bool value = settings.includePluginDependencies;
        if (!Gui.Checkbox("##value", ref value))
        {
            return false;
        }
        settings.includePluginDependencies = value;
        return true;
    }

    private static bool DrawTargetChoice(
        BuildSettings settings,
        BuildTargetID target,
        BuildPipeline buildPipeline
    ) {
        bool selected = settings.gameTarget == target;
        bool changed = Gui.Selectable(GetTargetLabel(target, buildPipeline), selected);
        if (changed)
        {
            settings.gameTarget = target;
        }
        if (selected)
        {
            Gui.SetItemDefaultFocus();
        }
        return changed;
    }

    private static string GetTargetLabel(
        BuildTargetID target,
        BuildPipeline buildPipeline
    ) => buildPipeline.TryGetGameTargetDisplayName(target, out string displayName) ? displayName : $"Missing ({target})";
}
