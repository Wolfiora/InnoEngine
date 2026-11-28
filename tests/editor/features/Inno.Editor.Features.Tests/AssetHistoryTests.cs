using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Diagnostics;
using Inno.Core.IO;
using Inno.Core.Identity;
using Inno.Core.Input;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Core.Settings;
using Inno.Editor.Assets;
using Inno.Editor.Assets.ImGui;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Plugins.Authoring;

namespace Inno.Editor.Features.Tests;

public sealed class AssetHistoryTests : IDisposable
{
    private readonly EditorUISession m_ui = new();
    private readonly IdentityAllocator m_identities = new();
    private readonly IDisposable m_identityScope;
    private readonly string m_projectRoot = Path.Combine(Path.GetTempPath(), "InnoAssetHistoryTests", Guid.NewGuid().ToString("N"));
    private readonly ModuleHost m_modules;
    private readonly TypeCatalog m_types;
    private readonly SerializationRegistry m_serialization;
    private readonly DiagnosticHub m_diagnostics = new();
    private readonly LogRouter m_logs = new();
    private readonly AssetPipeline m_assets;
    private readonly PluginEnvironment m_plugins;
    private readonly ProjectSettingsStore m_settings;
    private readonly EditorInteractionRuntime m_runtime;

    public AssetHistoryTests()
    {
        string assetRoot = Path.Combine(m_projectRoot, "Assets");
        Directory.CreateDirectory(assetRoot);
        m_identityScope = m_identities.EnterScope();
        _ = typeof(AssetEditingModule);
        _ = typeof(TextAsset);
        m_modules = new ModuleHost(
            new ModuleHostOptions { catalogSource = new DotNetAssemblyCatalogSource(typeof(AssetHistoryTests).Assembly) }
        );
        m_types = new TypeCatalog(m_modules, new ReflectionTypeCatalogSource());
        m_serialization = new SerializationRegistry(m_types, new ReflectionSerializationMetadataSource());
        string libraryRoot = Path.Combine(m_projectRoot, "Library");
        string pluginRoot = Path.Combine(m_projectRoot, "Plugins");
        var pluginSources = new PluginSourceService(m_serialization, pluginRoot, libraryRoot);
        PluginScanResult pluginScan = pluginSources.Scan();
        AssetPipelineOptions options = AssetPipelineOptions.Create(assetRoot, libraryRoot);
        options = options with
        {
            enableFileSystemWatcher = false
        };
        m_assets = new AssetPipeline(m_modules, m_types, m_serialization, m_identities, m_diagnostics, m_logs, options);
        m_settings = new ProjectSettingsStore(
            new FileByteDocumentStore(Path.GetFullPath(Path.Combine(m_projectRoot, "Settings.Project.inno"))),
            m_types,
            m_serialization,
            new ProjectID("tests.editor"),
            AssetSerializationContext.Create(m_assets)
        );
        m_plugins = new PluginEnvironment(
            m_assets,
            m_settings,
            m_serialization,
            pluginRoot,
            libraryRoot,
            pluginScan,
            m_modules.generations
        );
        m_runtime = new EditorInteractionRuntime(
            new EditorContext(m_projectRoot, new EditorKeyboardPolicy(KeyModifier.Control, "Super")),
            m_types,
            m_logs,
            [m_types, m_serialization, m_identities, m_assets, m_plugins, m_ui]
        );
        m_runtime.Start();
    }

    public void Dispose()
    {
        m_runtime.Dispose();
        m_ui.Dispose();
        m_plugins.Dispose();
        m_assets.Dispose();
        m_settings.Dispose();
        m_serialization.Dispose();
        m_types.Dispose();
        m_modules.Dispose();
        m_logs.Dispose();
        m_identityScope.Dispose();
        if (Directory.Exists(m_projectRoot))
        {
            Directory.Delete(m_projectRoot, recursive: true);
        }
    }

    [Fact]
    public void MultiSelectionDeleteUsesOneAtomicHistoryEntry()
    {
        m_assets.CreateDirectory(AssetPath.Project("First"));
        m_assets.CreateDirectory(AssetPath.Project("First/Child"));
        m_assets.CreateDirectory(AssetPath.Project("Second"));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("First"), out AssetFileEntry first));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("First/Child"), out AssetFileEntry child));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("Second"), out AssetFileEntry second));
        m_runtime.interactions.SetSelection([child, first, second], child);
        Assert.True(m_runtime.interactions.ForSelection("panel/asset.file-browser", second).Execute("file-browser/delete").accepted);
        Assert.False(m_assets.TryGetFileSystemEntry(AssetPath.Project("First"), out _));
        Assert.False(m_assets.TryGetFileSystemEntry(AssetPath.Project("Second"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("First/Child"), out _));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("Second"), out _));
    }

    [Fact]
    public void CreateFolderUndoAndRedoUseTheAssetDatabase()
    {
        EditorInteraction interaction = m_runtime.interactions.For("panel/asset.file-browser", string.Empty);
        Assert.True(interaction.Execute("file-browser/create-folder", string.Empty).accepted);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("New Folder"), out AssetFileEntry created));
        Assert.True(created.isDirectory);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.False(m_assets.TryGetFileSystemEntry(AssetPath.Project("New Folder"), out _));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("New Folder"), out _));
    }

    [Fact]
    public void DeleteFolderUndoRestoresIdentityMetadataAndEmptyDescendants()
    {
        m_assets.CreateDirectory(AssetPath.Project("Folder"));
        m_assets.CreateDirectory(AssetPath.Project("Folder/Empty"));
        Assert.True(m_assets.TryGetPersistentID(AssetPath.Project("Folder"), out Guid folderID));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("Folder"), out AssetFileEntry folder));
        Assert.True(m_runtime.interactions.For("panel/asset.file-browser", folder).Execute("file-browser/delete").accepted);
        Assert.False(m_assets.TryGetFileSystemEntry(AssetPath.Project("Folder"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("Folder/Empty"), out AssetFileEntry restoredEmpty));
        Assert.True(restoredEmpty.isDirectory);
        Assert.True(m_assets.TryGetPersistentID(AssetPath.Project("Folder"), out Guid restoredID));
        Assert.Equal(folderID, restoredID);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.False(m_assets.TryGetFileSystemEntry(AssetPath.Project("Folder"), out _));
    }

    [Fact]
    public void AssetDeleteHistorySurvivesATypeCatalogRefresh()
    {
        m_assets.CreateDirectory(AssetPath.Project("ReloadSafe"));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("ReloadSafe"), out AssetFileEntry folder));
        Assert.True(m_runtime.interactions.For("panel/asset.file-browser", folder).Execute("file-browser/delete").accepted);
        m_types.Rebuild();
        _ = m_runtime.panelCount;
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("ReloadSafe"), out _));
    }

    [Fact]
    public void FileBrowserDropMovesFilesAndFoldersWithUndoRedo()
    {
        m_assets.CreateDirectory(AssetPath.Project("From"));
        m_assets.CreateDirectory(AssetPath.Project("From/Folder"));
        m_assets.CreateDirectory(AssetPath.Project("From/Folder/Child"));
        m_assets.CreateDirectory(AssetPath.Project("To"));
        Assert.True(m_assets.Save(AssetPath.Project("From/Value.txt"), new TextAsset("value")));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Value.txt"), out AssetFileEntry file));
        RuntimeIdentity fileToken = m_runtime.interactions
            .For("panel/asset.file-browser", file)
            .BeginDrag(new EditorDragData(file, "Value.txt"));
        EditorInteraction destination = m_runtime.interactions.For("panel/asset.file-browser", "To");
        Assert.True(destination.QueryDrop(fileToken, EditorDropPlacement.Into).canDrop);
        Assert.True(destination.Drop(fileToken, EditorDropPlacement.Into).accepted);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("To/Value.txt"), out _));
        Assert.False(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Value.txt"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Value.txt"), out _));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("To/Value.txt"), out _));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Folder"), out AssetFileEntry folder));
        RuntimeIdentity folderToken = m_runtime.interactions
            .For("panel/asset.file-browser", folder)
            .BeginDrag(new EditorDragData(folder, "Folder"));
        Assert.True(destination.QueryDrop(folderToken, EditorDropPlacement.Into).canDrop);
        Assert.True(destination.Drop(folderToken, EditorDropPlacement.Into).accepted);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("To/Folder/Child"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Folder/Child"), out _));
    }

    [Fact]
    public void FileBrowserDropRejectsAFolderOwnDescendantAndNameCollisions()
    {
        m_assets.CreateDirectory(AssetPath.Project("Source"));
        m_assets.CreateDirectory(AssetPath.Project("Source/Child"));
        m_assets.CreateDirectory(AssetPath.Project("Target"));
        m_assets.CreateDirectory(AssetPath.Project("Target/Source"));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("Source"), out AssetFileEntry source));
        RuntimeIdentity descendantToken = m_runtime.interactions
            .For("panel/asset.file-browser", source)
            .BeginDrag(new EditorDragData(source, "Source"));
        Assert.False(
            m_runtime.interactions
                .For("panel/asset.file-browser", "Source/Child")
                .QueryDrop(descendantToken, EditorDropPlacement.Into).canDrop
        );
        RuntimeIdentity collisionToken = m_runtime.interactions
            .For("panel/asset.file-browser", source)
            .BeginDrag(new EditorDragData(source, "Source"));
        Assert.False(
            m_runtime.interactions.For("panel/asset.file-browser", "Target").QueryDrop(collisionToken, EditorDropPlacement.Into).canDrop
        );
    }
}
