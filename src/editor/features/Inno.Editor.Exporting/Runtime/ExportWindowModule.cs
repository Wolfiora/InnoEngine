using System;
using System.Collections.Generic;
using System.IO;
using Inno.Build;
using Inno.Build.Managed;
using Inno.Core.Settings;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

namespace Inno.Editor.Exporting;

/// <summary>
/// Provides the current export draft and delegates build execution to the session's export service.
/// </summary>
[EditorModule("export.windows", order = 310)]
public sealed class ExportWindowModule : EditorModule
{
    private EditorContext m_editor = null!;
    private EditorExportService m_exports = null!;
    private BuildSettingsStore m_buildSettings = null!;
    private ProjectSettingsStore m_projectSettings = null!;
    private long? m_pluginOperation;
    private long? m_gameOperation;
    private string m_formError = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the plugin export draft is open.
    /// </summary>
    public bool isPluginVisible { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the game export draft is open.
    /// </summary>
    public bool isGameVisible { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the submitted game export is still running.
    /// </summary>
    public bool isGameProgressVisible => gameProgress is { isBusy: true };

    /// <summary>
    /// Gets a value indicating whether the session is building a plugin.
    /// </summary>
    public bool isPluginBusy => m_exports.isPluginBusy;

    /// <summary>
    /// Gets a value indicating whether the session is preparing or building a game.
    /// </summary>
    public bool isGameBusy => m_exports.isGameBusy;

    /// <summary>
    /// Gets the project identity used for the plugin package.
    /// </summary>
    public string pluginID => m_projectSettings.projectID.value;

    /// <summary>
    /// Gets or sets the draft plugin display name.
    /// </summary>
    public string pluginDisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the draft package destination.
    /// </summary>
    public string pluginOutputPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the installed Plugin IDs required by the draft package.
    /// </summary>
    public IReadOnlyList<string> pluginDependencyIDs { get; set; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether to include dependency packages in the export.
    /// </summary>
    public bool includePluginDependencies { get; set; }

    /// <summary>
    /// Gets the project identity used by the exported Player.
    /// </summary>
    public string gameApplicationID => m_projectSettings.projectID.value;

    /// <summary>
    /// Gets or sets the draft Player product name.
    /// </summary>
    public string gameProductName { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the draft Player persistent data path.
    /// </summary>
    public string gamePersistentDataPath { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the draft startup scene path relative to the project's Assets directory.
    /// </summary>
    public string gameStartupScene { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the draft game output directory.
    /// </summary>
    public string gameOutputDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the draft Player window width in pixels.
    /// </summary>
    public int gameWindowWidth { get; set; } = 1280;

    /// <summary>
    /// Gets or sets the draft Player window height in pixels.
    /// </summary>
    public int gameWindowHeight { get; set; } = 720;

    /// <summary>
    /// Gets or sets the draft Player build target.
    /// </summary>
    public BuildTargetID gameTarget { get; set; }

    /// <summary>
    /// Gets or sets the draft managed deployment override.
    /// </summary>
    public ManagedDeploymentID? gameManagedDeployment { get; set; }

    /// <summary>
    /// Gets the managed deployment implementations for the selected build target.
    /// </summary>
    public IReadOnlyList<ManagedDeploymentID> availableManagedDeployments => m_exports.GetManagedDeployments(gameTarget);

    /// <summary>
    /// Gets the game targets registered with the Build distribution.
    /// </summary>
    public IReadOnlyList<BuildTargetID> availableGameTargets => m_exports.availableGameTargets;

    /// <summary>
    /// Gets progress for the plugin draft's most recent submission, or null before submission.
    /// </summary>
    public EditorExportProgress? pluginProgress => GetProgress(m_pluginOperation);

    /// <summary>
    /// Gets progress for the game draft's most recent submission, or null before submission.
    /// </summary>
    public EditorExportProgress? gameProgress => GetProgress(m_gameOperation);

    /// <summary>
    /// Gets the error encountered while loading the current draft's defaults, if any.
    /// </summary>
    public string formError => m_formError;

    /// <summary>
    /// Returns the display label for a registered game target.
    /// </summary>
    /// <param name="target">
    /// The target to display.
    /// </param>
    /// <returns>
    /// The display label, including an unavailable indication if the target is missing.
    /// </returns>
    public string GetGameTargetDisplayName(BuildTargetID target) => m_exports.GetGameTargetDisplayName(target);

    /// <summary>
    /// Submits the plugin draft to the export service.
    /// </summary>
    public void BeginPluginExport()
    {
        m_formError = string.Empty;
        m_exports.StartPlugin(
            new PluginBuildRequest
            {
                pluginID = pluginID,
                displayName = pluginDisplayName,
                outputPath = ResolveOutputPath(pluginOutputPath),
                dependencies = [.. pluginDependencyIDs],
                includeDependencies = includePluginDependencies
            }
        );
        m_pluginOperation = m_exports.progress.operationID;
    }

    /// <summary>
    /// Submits the game draft to the export service for preparation and build.
    /// </summary>
    public void BeginGameExport()
    {
        m_formError = string.Empty;
        m_exports.StartGame(
            new GameBuildRequest
            {
                profile = new BuildProfile
                {
                    applicationId = gameApplicationID,
                    productName = gameProductName,
                    persistentDataPath = gamePersistentDataPath,
                    startupScene = gameStartupScene,
                    target = gameTarget,
                    managedDeployment = gameManagedDeployment,
                    windowWidth = gameWindowWidth,
                    windowHeight = gameWindowHeight
                },
                outputDirectory = ResolveOutputPath(gameOutputDirectory)
            }
        );
        m_gameOperation = m_exports.progress.operationID;
        isGameVisible = false;
    }

    /// <summary>
    /// Requests cancellation while the observed operation still owns the export service.
    /// </summary>
    /// <param name="operationID">
    /// The operation observed by the caller.
    /// </param>
    public void Cancel(long operationID) => m_exports.Cancel(operationID);

    /// <summary>
    /// Closes the plugin draft and requests cancellation of an active plugin export.
    /// </summary>
    public void ClosePlugin()
    {
        if (pluginProgress is { isBusy: true } active)
        {
            m_exports.Cancel(active.operationID);
        }
        m_pluginOperation = null;
        isPluginVisible = false;
    }

    /// <summary>
    /// Closes the game draft and requests cancellation of an active game export.
    /// </summary>
    public void CloseGame()
    {
        if (gameProgress is { isBusy: true } active)
        {
            m_exports.Cancel(active.operationID);
        }
        m_gameOperation = null;
        isGameVisible = false;
    }

    /// <inheritdoc/>
    protected override void OnStart(EditorContext context)
    {
        m_editor = context;
        m_exports = context.modules.Get<EditorExportService>();
        m_buildSettings = context.services.Get<BuildSettingsStore>();
        m_projectSettings = context.services.Get<ProjectSettingsStore>();
    }

    internal void OpenPlugin()
    {
        if (isPluginBusy || isGameBusy || isPluginVisible)
        {
            return;
        }
        CloseGame();
        BuildSettings defaults = LoadBuildSettings();
        pluginDisplayName = defaults.pluginDisplayName;
        pluginOutputPath = defaults.pluginOutputPath;
        pluginDependencyIDs = [];
        includePluginDependencies = defaults.includePluginDependencies;
        isPluginVisible = true;
    }

    internal void OpenGame()
    {
        if (isPluginBusy || isGameBusy || isGameVisible)
        {
            return;
        }
        ClosePlugin();
        BuildSettings defaults = LoadBuildSettings();
        gameProductName = defaults.gameProductName;
        gamePersistentDataPath = defaults.gamePersistentDataPath;
        gameStartupScene = defaults.gameStartupScene;
        gameOutputDirectory = defaults.gameOutputDirectory;
        gameWindowWidth = defaults.gameWindowWidth;
        gameWindowHeight = defaults.gameWindowHeight;
        gameTarget = defaults.gameTarget;
        gameManagedDeployment = defaults.gameManagedDeployment;
        isGameVisible = true;
    }

    private EditorExportProgress? GetProgress(long? operation)
    {
        EditorExportProgress snapshot = m_exports.progress;
        return snapshot.operationID == operation ? snapshot : null;
    }

    private BuildSettings LoadBuildSettings()
    {
        m_formError = string.Empty;
        try
        {
            return m_buildSettings.Load();
        }
        catch (Exception exception) when (exception is IOException
                                          or InvalidDataException
                                          or InvalidOperationException
                                          or UnauthorizedAccessException)
        {
            m_formError = exception.Message;
            return m_buildSettings.defaultSettings;
        }
    }

    private string ResolveOutputPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }
        return Path.IsPathFullyQualified(path) ? Path.GetFullPath(path) : Path.GetFullPath(path, m_editor.projectDirectory);
    }
}
