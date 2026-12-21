using System;
using System.IO;
using Xunit;
using Inno.Adapter.Modules.DotNet;
using Inno.Adapter.Serialization.DotNet;
using Inno.Adapter.UI;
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
using Inno.Editor.UI;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Types;
using Inno.Input;
using Inno.Plugins.Authoring;
using Inno.UI;
using Inno.UI.Assets;

namespace Inno.Editor.Features.Tests;

public sealed class AssetHistoryTests : IDisposable
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private readonly EditorTextDocuments m_editorTextDocuments = new();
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
        _ = typeof(InputActionProfile);
        _ = typeof(UIDocumentPreview);
        _ = typeof(UIDocumentImporter);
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
            [m_types, m_serialization, m_identities, m_assets, m_plugins, new UIBackendCatalog([])],
            moduleIDs: [
                "assets.fallback-inspection",
                "assets.editing",
                "assets.import-settings-edits",
                "assets.data-documents",
                "assets.module-configuration",
                "ui.documents",
                "ui.document-preview"
            ]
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
    public void InputProfileCaptureEditsOneDraftAndSharesUndoAndSave()
    {
        EditorInteraction actions = m_runtime.interactions.For("editor/global");
        EditorActionResult create = actions.Execute(
            AssetActionIDs.CREATE_ASSET,
            new AssetCreationRequest { template = "inno.input.profile" }
        );
        Assert.True(create.succeeded, create.message);
        AssetPath path = AssetPath.Project("Input Actions.iasset");
        Assert.True(m_runtime.interactions.TryGetModule(out DataAssetDocuments? documents));
        Guid id = documents!.Open(path);
        DataAssetInspection initial = documents.Inspect(id);
        var capture = new InputBindingCapture();
        capture.Begin(id, initial.revision, "confirm", "gamepad");
        capture.Cancel();
        Assert.Null(capture.Complete(InputActionBinding.KEYBOARD_ID, nameof(KeyCode.Enter), KeyModifier.None));
        capture.Begin(id, initial.revision, "confirm", "gamepad");
        InputBindingEdit edit = capture.Complete(InputActionBinding.KEYBOARD_ID, nameof(KeyCode.Enter), KeyModifier.None)!;
        EditorActionResult applied = actions.Execute(AssetActionIDs.EDIT_INPUT_BINDING, edit);
        Assert.True(applied.succeeded, applied.message);
        Assert.Single(documents.GetInputConflicts(id));
        Assert.Equal(EditorActionStatus.Conflict, actions.Execute(AssetActionIDs.EDIT_INPUT_BINDING, edit).status);
        Assert.Equal(Gamepad.TYPE_ID, m_assets.Load<InputActionProfile>(path)!.maps[0].actions[0].bindings[1].deviceID);

        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.Empty(documents.GetInputConflicts(id));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.Single(documents.GetInputConflicts(id));
        Assert.True(actions.Execute(EditorDocumentActionIDs.SAVE, initial.documentID).succeeded);
        Assert.Equal(InputActionBinding.KEYBOARD_ID, m_assets.Load<InputActionProfile>(path)!.maps[0].actions[0].bindings[1].deviceID);
    }

    [Fact]
    public void CustomUIDocumentKeepsSourceThroughSharedEditsUndoAndSave()
    {
        const string INITIAL = "hud|  source  \n";
        const string DRAFT = "hud|   new source  \n";
        const string IMPLEMENTATION = "tests.ui.plain-hud";
        AssetPath path = AssetPath.Project("Hud.iuidocument");
        string fullPath = Path.Combine(m_projectRoot, "Assets", path.localPath);
        File.WriteAllText(fullPath, INITIAL);
        AssetImportSettingsSnapshot settings = m_assets.GetImportSettings(path);
        var frontend = new PlainHUDFrontend();
        Assert.True(
            m_assets.SaveImportSettings(
                path,
                new UIDocumentImportSettings { languageId = frontend.languageID.value, implementationId = IMPLEMENTATION },
                settings.fingerprint
            )
        );
        Assert.Equal("source", m_assets.Load<UIDocumentAsset>(path).source?.text);
        Assert.True(m_assets.TryGetFileSystemEntry(path, out AssetFileEntry entry));
        IEditorInteractionHost interactions = m_runtime.interactions;
        Assert.True(interactions.For("panel/asset.file-browser", entry).Execute(AssetActionIDs.OPEN).succeeded);

        EditorDocumentContext document = Assert.Single(interactions.documents.documents);
        IEditorTextDocumentProvider provider = Assert.IsAssignableFrom<IEditorTextDocumentProvider>(
            m_editorTextDocuments.Find(interactions, document)
        );
        Assert.True(provider.TryRead(document, out EditorTextSnapshot? initial));
        Assert.Equal(frontend.languageID.value, initial!.languageID);
        Assert.Equal(INITIAL, initial.text);
        EditorActionRequest edit = Assert.IsType<EditorActionRequest>(provider.CreateEdit(initial, DRAFT));
        Assert.Equal(EditorDocumentActionIDs.EDIT_TEXT, edit.action);
        Assert.True(interactions.Execute(edit).succeeded);
        var read = new EditorQueryRequest("documents/text", argumentJson: $"\"{document.documentID:D}\"");
        Assert.Equal(DRAFT, Assert.IsType<EditorTextSnapshot>(interactions.CaptureQuery(read).value).text);
        EditorActionRequest close = interactions.CreateRequest("documents/close", document.documentID);
        Assert.Equal(EditorActionStatus.Conflict, interactions.Execute(close).status);
        Assert.Equal(INITIAL, File.ReadAllText(fullPath));
        Assert.True(interactions.history.Undo().succeeded);
        Assert.True(provider.TryRead(document, out EditorTextSnapshot? undone));
        Assert.Equal(INITIAL, undone!.text);
        Assert.True(interactions.history.Redo().succeeded);

        Assert.True(interactions.TryGetModule(out UIDocumentPreview? preview));
        Assert.True(preview!.CanCapture(document));
        var view = new UIContextOptions("Draft preview", 640, 360, 2f);
        Assert.True(provider.TryRead(document, out EditorTextSnapshot? edited));
        Assert.True(
            interactions.Execute(Assert.IsType<EditorActionRequest>(provider.CreateEdit(edited!, "malformed"))).succeeded
        );
        var (failedFrame, diagnostics) = preview.Capture(document, view);
        Assert.Null(failedFrame);
        Assert.Equal("HUD_HEADER", Assert.Single(diagnostics).code);
        Assert.Equal(INITIAL, File.ReadAllText(fullPath));
        Assert.True(interactions.history.Undo().succeeded);

        var (unavailableFrame, unavailable) = preview.Capture(document, view);
        Assert.Null(unavailableFrame);
        Assert.Contains(IMPLEMENTATION, Assert.Single(unavailable).message);
        EditorActionRequest save = interactions.CreateRequest(EditorDocumentActionIDs.SAVE, document.documentID);
        Assert.True(interactions.Execute(save).succeeded);
        Assert.Equal(DRAFT, File.ReadAllText(fullPath));
        Assert.True(interactions.Execute(close).succeeded);
    }

    [Fact]
    public void FallbackInspectionReadsCatalogAndVisibleSerializedPropertiesWithoutEditing()
    {
        AssetPath path = AssetPath.Project("Readme.txt");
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
        AssetPath path = AssetPath.Project("Readme.txt");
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
    public void AssetMoveMovesFilesAndFoldersWithUndoRedo()
    {
        m_assets.CreateDirectory(AssetPath.Project("From"));
        m_assets.CreateDirectory(AssetPath.Project("From/Folder"));
        m_assets.CreateDirectory(AssetPath.Project("From/Folder/Child"));
        m_assets.CreateDirectory(AssetPath.Project("To"));
        Assert.True(m_assets.Save(AssetPath.Project("From/Value.txt"), new TextAsset("value")));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Value.txt"), out AssetFileEntry file));
        EditorInteraction moveFile = m_runtime.interactions.For("panel/asset.file-browser", file);
        Assert.True(moveFile.Execute(AssetActionIDs.MOVE, "To").accepted);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("To/Value.txt"), out _));
        Assert.False(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Value.txt"), out _));
        Assert.True(m_runtime.interactions.history.Undo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Value.txt"), out _));
        Assert.True(m_runtime.interactions.history.Redo().succeeded);
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("To/Value.txt"), out _));
        Assert.True(m_assets.TryGetFileSystemEntry(AssetPath.Project("From/Folder"), out AssetFileEntry folder));
        EditorInteraction moveFolder = m_runtime.interactions.For("panel/asset.file-browser", folder);
        Assert.True(moveFolder.Execute(AssetActionIDs.MOVE, "To").accepted);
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
        EditorInteraction move = m_runtime.interactions.For("panel/asset.file-browser", source);
        Assert.False(move.Execute(AssetActionIDs.MOVE, "Source/Child").accepted);
        Assert.False(move.Execute(AssetActionIDs.MOVE, "Target").accepted);
    }
}
