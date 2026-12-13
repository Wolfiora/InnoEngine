using System;
using System.Linq;
using Avalonia.Controls;
using Inno.Build;
using Inno.Build.Managed;
using Inno.Editor.SettingsEditing;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaSettingsWindow
{
    private Control? CreateBuildField(SettingsField field)
    {
        BuildSettings value = m_session.buildValue;
        return field.buildKey switch
        {
            BuildSettingsKey.GameProductName => Text(value.gameProductName, text => value.gameProductName = text),
            BuildSettingsKey.GamePersistentDataPath => Text(value.gamePersistentDataPath, text => value.gamePersistentDataPath = text),
            BuildSettingsKey.GameStartupScene => Text(value.gameStartupScene, text => value.gameStartupScene = text),
            BuildSettingsKey.GameOutputDirectory => Text(value.gameOutputDirectory, text => value.gameOutputDirectory = text),
            BuildSettingsKey.GameWindowWidth => PositiveInt(value.gameWindowWidth, width => value.gameWindowWidth = width),
            BuildSettingsKey.GameWindowHeight => PositiveInt(value.gameWindowHeight, height => value.gameWindowHeight = height),
            BuildSettingsKey.GameTarget => GameTarget(value),
            BuildSettingsKey.GameManagedDeployment => ManagedDeployment(value),
            BuildSettingsKey.PluginDisplayName => Text(value.pluginDisplayName, text => value.pluginDisplayName = text),
            BuildSettingsKey.PluginOutputPath => Text(value.pluginOutputPath, text => value.pluginOutputPath = text),
            BuildSettingsKey.IncludePluginDependencies => Check(
                value.includePluginDependencies,
                include => value.includePluginDependencies = include
            ),
            _ => null
        };
    }

    private TextBox Text(
        string value,
        Action<string> update
    ) => AvaloniaFormFields.Text(value, text =>
    {
        update(text);
        UpdateButtons();
    });

    private NumericUpDown PositiveInt(
        int value,
        Action<int> update
    ) => AvaloniaFormFields.PositiveInt(value, number =>
    {
        update(number);
        UpdateButtons();
    });

    private CheckBox Check(
        bool value,
        Action<bool> update
    ) => AvaloniaFormFields.Check(value, enabled =>
    {
        update(enabled);
        UpdateButtons();
    });

    private ComboBox GameTarget(BuildSettings value)
    {
        BuildTargetID[] targets = m_session.availableGameTargets.Append(value.gameTarget).Distinct().ToArray();
        return AvaloniaFormFields.Select(targets, value.gameTarget, m_session.GetGameTargetLabel, target =>
        {
            value.gameTarget = target;
            RenderPage();
        });
    }

    private ComboBox ManagedDeployment(BuildSettings value)
    {
        ManagedDeploymentID?[] modes = m_session.GetManagedDeployments()
            .Select(static mode => (ManagedDeploymentID?)mode)
            .Prepend(null)
            .Append(value.gameManagedDeployment)
            .Distinct()
            .ToArray();
        return AvaloniaFormFields.Select(modes, value.gameManagedDeployment, static mode => mode?.value ?? "Platform default", mode =>
        {
            value.gameManagedDeployment = mode;
            UpdateButtons();
        });
    }
}
