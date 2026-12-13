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
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Plugins.Authoring;

namespace Inno.Editor.Features.Tests;

public sealed class AssetHistoryTests : IDisposable
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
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
        var options = new AssetPipelineOptions(assetRoot, libraryRoot);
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
            m_assetSerializationContext.Create(m_assets)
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
            [m_types, m_serialization, m_identities, m_assets, m_plugins]
        );
        m_runtime.Start();
    }

    public void Dispose()
    {
        m_runtime.Dispose();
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
    public void FallbackInspectionReadsCatalogAndVisibleSerializedPropertiesWithoutEditing()
    {
        var path = new AssetPath(new AssetSourceID(), "Readme.txt");
        Assert.True(m_assets.Save(path, new TextAsset("Hello")));
        Assert.True(m_assets.TryGetInfo(path, out AssetInfo? info));
        Assert.True(m_runtime.interactions.TryGetModule(out AssetFallbackInspection? inspection));
        var (kind, rows, diagnostics) = inspection!.Inspect(path, m_assets.Load<TextAsset>(path));

        Assert.Equal(nameof(TextAsset), kind);
        Assert.Contains(("Name", "Readme.txt"), rows);
        Assert.Contains(("Path", path.ToString()), rows);
        Assert.Contains(("GUID", info!.persistentID.ToString("D")), rows);
        Assert.Contains(("Size", "5 bytes"), rows);
        Assert.Contains(rows, static row => row.label == "Modified");
        Assert.Contains(("Importer", "inno.assets.text"), rows);
        Assert.Contains(("Import state", "Imported"), rows);
        Assert.Contains(("Diagnostics", "0"), rows);
        Assert.Contains(("content", "\"Hello\""), rows);
        Assert.DoesNotContain(rows, static row => row.label == nameof(AssetObject.assetPath));
        Assert.Empty(diagnostics);
        Assert.Equal("Hello", File.ReadAllText(Path.Combine(m_projectRoot, "Assets", "Readme.txt")));
    }

    [Fact]
    public void FallbackInspectionKeepsCatalogRowsWhenSettingsAreUnreadable()
    {
        var path = new AssetPath(new AssetSourceID(), "Readme.txt");
        Assert.True(m_assets.Save(path, new TextAsset("Hello")));
        File.WriteAllText(Path.Combine(m_projectRoot, "Assets", "Readme.txt.imeta"), "invalid metadata");
        Assert.Throws<InvalidDataException>(() => m_assets.GetImportSettings(path));
        Assert.True(m_runtime.interactions.TryGetModule(out AssetFallbackInspection? inspection));

        var (_, rows, _) = inspection!.Inspect(path, null);

        Assert.Contains(("Importer", "inno.assets.text"), rows);
        Assert.Contains(rows, static row => row.label == "Import settings");
    }

    [Fact]
    public void MultiSelectionDeleteUsesOneAtomicHistoryEntry()
    {
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "First"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "First/Child"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "Second"));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "First"), out AssetFileEntry first));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "First/Child"), out AssetFileEntry child));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Second"), out AssetFileEntry second));
        m_runtime.interactions.SetSelection([child, first, second], child);
        Assert.True(m_runtime.interactions.ForSelection("panel/asset.file-browser", second).Execute("file-browser/delete").accepted);
        Assert.False(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "First"), out _));
        Assert.False(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Second"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "First/Child"), out _));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Second"), out _));
    }

    [Fact]
    public void CreateFolderUndoAndRedoUseTheAssetDatabase()
    {
        EditorInteraction interaction = m_runtime.interactions.For("panel/asset.file-browser", string.Empty);
        Assert.True(interaction.Execute("file-browser/create-folder", string.Empty).accepted);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Folder"), out AssetFileEntry created));
        Assert.True(created.isDirectory);
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.False(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Folder"), out _));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "New Folder"), out _));
    }

    [Fact]
    public void DeleteFolderUndoRestoresIdentityMetadataAndEmptyDescendants()
    {
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "Folder"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "Folder/Empty"));
        Assert.True(m_assets.TryGetPersistentID(new AssetPath(new AssetSourceID(), "Folder"), out Guid folderID));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Folder"), out AssetFileEntry folder));
        Assert.True(m_runtime.interactions.For("panel/asset.file-browser", folder).Execute("file-browser/delete").accepted);
        Assert.False(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Folder"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Folder/Empty"), out AssetFileEntry restoredEmpty));
        Assert.True(restoredEmpty.isDirectory);
        Assert.True(m_assets.TryGetPersistentID(new AssetPath(new AssetSourceID(), "Folder"), out Guid restoredID));
        Assert.Equal(folderID, restoredID);
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.False(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Folder"), out _));
    }

    [Fact]
    public void AssetDeleteHistorySurvivesATypeCatalogRefresh()
    {
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "ReloadSafe"));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "ReloadSafe"), out AssetFileEntry folder));
        Assert.True(m_runtime.interactions.For("panel/asset.file-browser", folder).Execute("file-browser/delete").accepted);
        m_types.Rebuild();
        _ = m_runtime.panelCount;
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "ReloadSafe"), out _));
    }

    [Fact]
    public void AssetMoveMovesFilesAndFoldersWithUndoRedo()
    {
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "From"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "From/Folder"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "From/Folder/Child"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "To"));
        Assert.True(m_assets.Save(new AssetPath(new AssetSourceID(), "From/Value.txt"), new TextAsset("value")));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "From/Value.txt"), out AssetFileEntry file));
        EditorInteraction moveFile = m_runtime.interactions.For("panel/asset.file-browser", file);
        Assert.True(moveFile.Execute(AssetActionIDs.MOVE, "To").accepted);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "To/Value.txt"), out _));
        Assert.False(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "From/Value.txt"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "From/Value.txt"), out _));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "To/Value.txt"), out _));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "From/Folder"), out AssetFileEntry folder));
        EditorInteraction moveFolder = m_runtime.interactions.For("panel/asset.file-browser", folder);
        Assert.True(moveFolder.Execute(AssetActionIDs.MOVE, "To").accepted);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "To/Folder/Child"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "From/Folder/Child"), out _));
    }

    [Fact]
    public void FileBrowserDropRejectsAFolderOwnDescendantAndNameCollisions()
    {
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "Source"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "Source/Child"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "Target"));
        m_assets.CreateDirectory(new AssetPath(new AssetSourceID(), "Target/Source"));
        Assert.True(m_assets.TryGetFileSystemEntry(new AssetPath(new AssetSourceID(), "Source"), out AssetFileEntry source));
        EditorInteraction move = m_runtime.interactions.For("panel/asset.file-browser", source);
        Assert.False(move.Execute(AssetActionIDs.MOVE, "Source/Child").accepted);
        Assert.False(move.Execute(AssetActionIDs.MOVE, "Target").accepted);
    }
}
