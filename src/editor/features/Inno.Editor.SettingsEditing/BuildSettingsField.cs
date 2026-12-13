using System;
using System.Collections.Generic;
using Inno.Build;

namespace Inno.Editor.SettingsEditing;

internal sealed class BuildSettingsField
{
    internal BuildSettingsField(
        BuildSettingsKey key,
        string path,
        string section,
        string description
    ) {
        this.key = key;
        this.path = path;
        this.pagePath = path[..path.LastIndexOf('/')];
        this.label = path[(path.LastIndexOf('/') + 1)..];
        this.section = section;
        this.description = description;
    }

    internal static IReadOnlyList<BuildSettingsField> fields { get; } =
    [
        new BuildSettingsField(
            BuildSettingsKey.GameProductName,
            "Build/Game/Product Name",
            "Game Export Defaults",
            "Player-facing product name copied into each game export."
        ),
        new BuildSettingsField(
            BuildSettingsKey.GamePersistentDataPath,
            "Build/Game/Persistent Data Folder",
            "Game Export Defaults",
            "Folder below local application data. Empty uses the Project ID; use portable names separated by '/'."
        ),
        new BuildSettingsField(
            BuildSettingsKey.GameStartupScene,
            "Build/Game/Startup Scene",
            "Game Export Defaults",
            "Mount-qualified Scene path loaded when the exported Player starts."
        ),
        new BuildSettingsField(
            BuildSettingsKey.GameWindowWidth,
            "Build/Game/Initial Window Width",
            "Game Export Defaults",
            "Initial logical Player window width."
        ),
        new BuildSettingsField(
            BuildSettingsKey.GameWindowHeight,
            "Build/Game/Initial Window Height",
            "Game Export Defaults",
            "Initial logical Player window height."
        ),
        new BuildSettingsField(
            BuildSettingsKey.GameTarget,
            "Build/Game/Target",
            "Game Export Defaults",
            "Platform target selected when the game export window opens."
        ),
        new BuildSettingsField(
            BuildSettingsKey.GameManagedDeployment,
            "Build/Game/Managed Deployment",
            "Game Export Defaults",
            "Selects the managed publisher independently of the platform. AOT compiles code before execution."
        ),
        new BuildSettingsField(
            BuildSettingsKey.GameOutputDirectory,
            "Build/Game/Output Directory",
            "Game Export Defaults",
            "Game output directory. Relative paths resolve from the project root."
        ),
        new BuildSettingsField(
            BuildSettingsKey.PluginDisplayName,
            "Build/Plugin/Display Name",
            "Plugin Export Defaults",
            "User-facing Plugin name copied into each Plugin export."
        ),
        new BuildSettingsField(
            BuildSettingsKey.PluginOutputPath,
            "Build/Plugin/Destination IPlugin",
            "Plugin Export Defaults",
            "Package destination ending in .iplugin. Relative paths resolve from the project root."
        ),
        new BuildSettingsField(
            BuildSettingsKey.IncludePluginDependencies,
            "Build/Plugin/Include Dependencies",
            "Plugin Export Defaults",
            "Whether dependency Plugin packages are embedded by default. Export changes remain temporary."
        )
    ];

    internal BuildSettingsKey key { get; }
    internal string path { get; }
    internal string pagePath { get; }
    internal string label { get; }
    internal string section { get; }
    internal string description { get; }

    internal bool IsDefault(
        BuildSettings settings,
        BuildSettings defaults
    ) => key switch
    {
        BuildSettingsKey.GameProductName => settings.gameProductName == defaults.gameProductName,
        BuildSettingsKey.GamePersistentDataPath => settings.gamePersistentDataPath == defaults.gamePersistentDataPath,
        BuildSettingsKey.GameStartupScene => settings.gameStartupScene == defaults.gameStartupScene,
        BuildSettingsKey.GameWindowWidth => settings.gameWindowWidth == defaults.gameWindowWidth,
        BuildSettingsKey.GameWindowHeight => settings.gameWindowHeight == defaults.gameWindowHeight,
        BuildSettingsKey.GameTarget => settings.gameTarget == defaults.gameTarget,
        BuildSettingsKey.GameManagedDeployment => settings.gameManagedDeployment == defaults.gameManagedDeployment,
        BuildSettingsKey.GameOutputDirectory => settings.gameOutputDirectory == defaults.gameOutputDirectory,
        BuildSettingsKey.PluginDisplayName => settings.pluginDisplayName == defaults.pluginDisplayName,
        BuildSettingsKey.PluginOutputPath => settings.pluginOutputPath == defaults.pluginOutputPath,
        BuildSettingsKey.IncludePluginDependencies => settings.includePluginDependencies == defaults.includePluginDependencies,
        _ => throw new InvalidOperationException($"Unknown Build Settings field '{key}'.")
    };

    internal void Reset(
        BuildSettings settings,
        BuildSettings defaults
    ) {
        switch (key)
        {
            case BuildSettingsKey.GameProductName:
                settings.gameProductName = defaults.gameProductName;
                break;
            case BuildSettingsKey.GamePersistentDataPath:
                settings.gamePersistentDataPath = defaults.gamePersistentDataPath;
                break;
            case BuildSettingsKey.GameStartupScene:
                settings.gameStartupScene = defaults.gameStartupScene;
                break;
            case BuildSettingsKey.GameWindowWidth:
                settings.gameWindowWidth = defaults.gameWindowWidth;
                break;
            case BuildSettingsKey.GameWindowHeight:
                settings.gameWindowHeight = defaults.gameWindowHeight;
                break;
            case BuildSettingsKey.GameManagedDeployment:
                settings.gameManagedDeployment = defaults.gameManagedDeployment;
                break;
            case BuildSettingsKey.GameTarget:
                settings.gameTarget = defaults.gameTarget;
                break;
            case BuildSettingsKey.GameOutputDirectory:
                settings.gameOutputDirectory = defaults.gameOutputDirectory;
                break;
            case BuildSettingsKey.PluginDisplayName:
                settings.pluginDisplayName = defaults.pluginDisplayName;
                break;
            case BuildSettingsKey.PluginOutputPath:
                settings.pluginOutputPath = defaults.pluginOutputPath;
                break;
            case BuildSettingsKey.IncludePluginDependencies:
                settings.includePluginDependencies = defaults.includePluginDependencies;
                break;
            default:
                throw new InvalidOperationException($"Unknown Build Settings field '{key}'.");
        }
    }

    internal static bool ValuesEqual(
        BuildSettings left,
        BuildSettings right
    ) => string.Equals(left.gameProductName, right.gameProductName, StringComparison.Ordinal)
         && string.Equals(left.gamePersistentDataPath, right.gamePersistentDataPath, StringComparison.Ordinal)
         && string.Equals(left.gameStartupScene, right.gameStartupScene, StringComparison.Ordinal)
         && string.Equals(left.gameOutputDirectory, right.gameOutputDirectory, StringComparison.Ordinal)
         && left.gameWindowWidth == right.gameWindowWidth
         && left.gameWindowHeight == right.gameWindowHeight
         && left.gameTarget == right.gameTarget
         && left.gameManagedDeployment == right.gameManagedDeployment
         && string.Equals(left.pluginDisplayName, right.pluginDisplayName, StringComparison.Ordinal)
         && string.Equals(left.pluginOutputPath, right.pluginOutputPath, StringComparison.Ordinal)
         && left.includePluginDependencies == right.includePluginDependencies;
}
