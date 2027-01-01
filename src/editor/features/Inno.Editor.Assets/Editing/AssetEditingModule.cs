using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Logging;
using Inno.Editor.Assets;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Types;
using Inno.Plugins.Authoring;
using Inno.Scripting.Api;

namespace Inno.Editor.Assets;

/// <summary>
/// Owns source mutations, asset extension dispatch and neutral shared-history records independently of presentation.
/// </summary>
[EditorModule("assets.editing", order = 90)]
public sealed partial class AssetEditingModule : EditorModule
{
    private readonly AssetSourceArchive m_assetSourceArchive = new();
    private readonly AssetReferenceChoices m_assetReferenceChoices = new();
    private readonly AssetScopeRules m_assetScopeRules = new();
    private AssetPipeline m_pipeline = default!;
    private AssetEditorRegistry m_editors = default!;
    private AssetCreationRegistry m_creations = default!;
    private IEditorInteractionHost m_interactions = default!;
    private Logger m_log = default!;
    private PluginEnvironment m_plugins = default!;
    private EditorContext? m_context;

    /// <summary>
    /// Gets the editor interaction owner used by source operations.
    /// </summary>
    [ScriptingApiIgnore]
    public IEditorInteractionHost interactions => m_interactions;

    /// <summary>
    /// Gets the authoritative authoring pipeline; mutations must use its existing ownership protocol.
    /// </summary>
    [ScriptingApiIgnore]
    public AssetPipeline pipeline => m_pipeline;

    /// <summary>
    /// Gets the current immutable creation menu declarations without retaining template instances.
    /// </summary>
    public IReadOnlyList<AssetCreationMenuAttribute> creationTemplates
        => m_creations.templates
            .Where(static registration => registration.declaration.showInCreateMenu)
            .Select(static registration => registration.declaration)
            .Concat(m_pipeline.templates.Where(static item => item.showInCreateMenu).Select(CreateMenu))
            .Concat(m_pipeline.dataTypes.Where(type => !m_pipeline.templates.Any(item => item.typeID == type.id)).Select(CreateMenu))
            .ToArray();

    /// <summary>
    /// Lists references for a neutral asset declaration captured by an Editor value contract.
    /// </summary>
    /// <param name="contract">
    /// The exact reference contract from the property snapshot.
    /// </param>
    /// <param name="scope">
    /// The maximum visibility scope of the field.
    /// </param>
    /// <returns>
    /// Mounted paths and persistent asset reference tokens.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<AssetReferenceChoice> GetReferenceChoices(
        string contract,
        AssetDeploymentScope scope
    ) => m_assetReferenceChoices.Read(m_pipeline, scope, type => DataAssetDocuments.MatchesType(type, contract), contract);

    /// <summary>
    /// Lists selectable references for a declared asset type in the supplied deployment scope.
    /// </summary>
    /// <param name="assetType">
    /// The asset type accepted by the field.
    /// </param>
    /// <param name="scope">
    /// The maximum visibility scope of the field.
    /// </param>
    /// <param name="owner">
    /// The asset holding the reference, when the field has a file owner.
    /// </param>
    /// <returns>
    /// Mounted paths and persistent asset reference tokens.
    /// </returns>
    [ScriptingApiIgnore]
    public IReadOnlyList<AssetReferenceChoice> GetReferenceChoices(
        Type assetType,
        AssetDeploymentScope scope,
        AssetPath? owner = null
    ) {
        ArgumentNullException.ThrowIfNull(assetType);
        if (owner is { } path)
        {
            AssetDeploymentScope ownerScope = m_assetScopeRules.ReadReferenceScope(path);
            if (AssetScopeRules.CanReference(scope, ownerScope))
            {
                scope = ownerScope;
            }
        }
        return m_assetReferenceChoices.Read(m_pipeline, scope, assetType.IsAssignableFrom);
    }

    /// <summary>
    /// Checks that a creation template and writable destination are available.
    /// </summary>
    /// <param name="directory">
    /// The source-relative writable destination directory.
    /// </param>
    /// <param name="templateID">
    /// The stable identity of a discovered creation template.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool CanCreateAsset(
        string directory,
        string templateID
    ) {
        if (!m_pipeline.isInitialized || !m_creations.TryGet(templateID, out _)
                                         && !m_pipeline.templates.Any(item => item.id == templateID)
                                         && !creationTemplates.Any(value => value.id == templateID)
        ) {
            return false;
        }
        AssetPath path = AssetPath.Parse(directory);
        AssetSourceMount? mount = m_pipeline.sourceMounts.FirstOrDefault(source => source.id == path.source);
        return mount is { isReadOnly: false }
               && (string.IsNullOrEmpty(path.localPath)
                   || m_pipeline.TryGetFileSystemEntry(path, out AssetFileEntry entry) && entry.isDirectory);
    }

    /// <summary>
    /// Creates and imports a source using a discovered template and records the committed change.
    /// </summary>
    /// <param name="directory">
    /// The source-relative writable destination directory.
    /// </param>
    /// <param name="templateID">
    /// The stable identity of a discovered creation template.
    /// </param>
    /// <returns>
    /// The committed source identity, or a validation result describing why the operation is unavailable.
    /// </returns>
    [ScriptingApiIgnore]
    public AssetFileEntry CreateAsset(
        string directory,
        string templateID
    ) {
        m_creations.TryGet(templateID, out AssetCreationRegistry.Registration? registration);
        AuthoringAssetTemplate? template = m_pipeline.templates.SingleOrDefault(item => item.id == templateID);
        AssetCreationMenuAttribute? declaration = registration?.declaration
                                                  ?? (template is null
                                                      ? creationTemplates.SingleOrDefault(item => item.id == templateID)
                                                      : CreateMenu(template));
        if (declaration is null)
        {
            throw new InvalidOperationException($"Asset creation template '{templateID}' is unavailable.");
        }

        if (!CanCreateAsset(directory, templateID))
        {
            throw new InvalidOperationException("The selected Asset directory is not writable.");
        }
        AssetPath parent = AssetPath.Parse(directory);
        AssetSourceMount mount = m_pipeline.sourceMounts.Single(source => source.id == parent.source);
        string prefix = parent.localPath.TrimEnd('/');
        if (prefix.Length != 0)
        {
            prefix += "/";
        }
        int suffix = 1;
        AssetPath path;
        do
        {
            string number = suffix == 1 ? string.Empty : " " + suffix;
            path = new AssetPath(parent.source, prefix + declaration.defaultName + number + declaration.extension);
            suffix++;
        }
        while (File.Exists(mount.Resolve(path.localPath)) || File.Exists(mount.Resolve(path.localPath) + ".imeta"));
        if (registration is null)
        {
            if (template is not null)
            {
                return CreateSource(path, m_pipeline.CreateTemplateSource(template));
            }
            AuthoringDataType type = m_pipeline.dataTypes.Single(item => $"inno.data.{item.id:D}" == templateID);
            return CreateSource(path, m_pipeline.CreateDataSource(type.id));
        }
        AssetObject candidate = registration.template.Create()
                                ?? throw new InvalidOperationException($"Asset creation template '{templateID}' returned no asset.");
        if (candidate.GetType() != registration.template.assetType)
        {
            throw new InvalidOperationException(
                $"Asset creation template '{templateID}' returned '{candidate.GetType().FullName}' " + $"instead of '{registration.template.assetType.FullName}'."
            );
        }

        AssetSourceStore sources = m_pipeline.CreateSourceStore();
        byte[] source = registration.template.Encode(
            new AssetCreationContext(sources.serializationServices),
            candidate
        ) ?? throw new InvalidOperationException($"Asset creation template '{templateID}' returned no source data.");
        return CreateSource(path, source);
    }

    /// <summary>
    /// Determines whether the active Plugin catalog owns a source mount.
    /// </summary>
    /// <param name="source">
    /// The source mount identity to query.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool IsPluginSource(AssetSourceID source) => m_plugins.TryGet(source, out _);

    /// <summary>
    /// Determines whether an indexed entry is the root of an installed Plugin.
    /// </summary>
    /// <param name="entry">
    /// The currently indexed source identity.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool IsPluginRoot(AssetFileEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return string.IsNullOrEmpty(entry.assetPath.localPath) && IsPluginSource(entry.source);
    }

    /// <summary>
    /// Captures the currently indexed source and extension metadata for one immediate operation.
    /// </summary>
    /// <param name="relativePath">
    /// The isolated source-relative path to resolve.
    /// </param>
    /// <param name="context">
    /// Receives the current source snapshot, or null when the source is unavailable.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryCreateContext(
        string relativePath,
        out AssetEditorContext? context
    ) {
        EditorContext editor = m_context ?? throw new InvalidOperationException("Asset editor module is not attached.");
        if (!m_pipeline.TryGetFileSystemEntry(AssetPath.Parse(relativePath), out AssetFileEntry entry))
        {
            context = null;
            return false;
        }

        _ = m_pipeline.TryGetInfo(AssetPath.Parse(relativePath), out AssetInfo? info);
        _ = m_pipeline.TryGetAssetType(AssetPath.Parse(relativePath), out Type? assetType);
        context = new AssetEditorContext(
            editor,
            entry.assetPath.ToString(),
            entry.name,
            entry.isDirectory,
            info,
            assetType,
            () => CreateDefaultDragData(entry)
        );
        return true;
    }

    /// <summary>
    /// Opens a source using its current asset editor extension and reports rejected or failed opens.
    /// </summary>
    /// <param name="context">
    /// The immutable metadata captured for this immediate source operation.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool Open(AssetEditorContext context)
    {
        AssetEditor editor = m_editors.Resolve(context.assetType);
        try
        {
            if (editor.CanOpen(context))
            {
                editor.Open(context);
                return true;
            }
            AssetPath path = AssetPath.Parse(context.relativePath);
            if (!context.isDirectory
                && m_assetScopeRules.ReadPathScope(path) != AssetDeploymentScope.Tests
                && m_interactions.TryGetModule(out DataAssetDocuments? documents) && documents is not null
                && documents.Supports(path)
            ) {
                documents.Open(path);
                return true;
            }
            return false;
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Failed to open asset '{0}': {1}", [context.relativePath, exception]);
            return false;
        }
    }

    /// <summary>
    /// Validates a requested name without modifying the source.
    /// </summary>
    /// <param name="context">
    /// The immutable metadata captured for this immediate source operation.
    /// </param>
    /// <param name="newName">
    /// The requested entry name without its protected file extension.
    /// </param>
    /// <returns>
    /// The committed source identity, or a validation result describing why the operation is unavailable.
    /// </returns>
    [ScriptingApiIgnore]
    public EditorValidationResult ValidateRename(
        AssetEditorContext context,
        string newName
    ) {
        AssetEditor editor = m_editors.Resolve(context.assetType);
        return ToEditorValidation(ValidateRename(editor, context, Normalize(context.relativePath), newName, validateEditor: true, out _));
    }

    /// <summary>
    /// Renames a source atomically and records its reversible history payload.
    /// </summary>
    /// <param name="context">
    /// The immutable metadata captured for this immediate source operation.
    /// </param>
    /// <param name="newName">
    /// The requested entry name without its protected file extension.
    /// </param>
    [ScriptingApiIgnore]
    public void Rename(
        AssetEditorContext context,
        string newName
    ) {
        AssetEditor editor = m_editors.Resolve(context.assetType);
        AssetOperationValidation validation = ValidateRename(
            editor,
            context,
            Normalize(context.relativePath),
            newName,
            validateEditor: false,
            out string targetPath
        );
        if (!validation.isValid)
        {
            throw new InvalidOperationException(validation.message);
        }
        string sourcePath = Normalize(context.relativePath);
        EditorHistoryResult result = MoveAsset(editor, context, sourcePath, targetPath);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
        var data = new AssetHistoryData(
            AssetHistoryOperationKind.Move,
            sourcePath,
            targetPath,
            isDirectory: context.isDirectory,
            archive: []
        );
        try
        {
            m_interactions.history.RecordApplied(
                "Rename Asset",
                new EditorHistoryChange(AssetHistoryKinds.SOURCE_OPERATION, EditorHistoryPayload.FromBytes(data.Encode()))
            );
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => RequireMove(editor, context, targetPath, sourcePath));
        }
    }

    /// <summary>
    /// Checks whether a source can move into the destination without a cycle or name collision.
    /// </summary>
    /// <param name="sourcePath">
    /// The current isolated source-relative path.
    /// </param>
    /// <param name="targetDirectory">
    /// The isolated destination directory.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool CanMoveToDirectory(
        string sourcePath,
        string targetDirectory
    ) => TryPrepareMove(sourcePath, targetDirectory, validateEditor: true, out _, out _, out _);

    /// <summary>
    /// Moves a source and records the committed mutation in the supplied history.
    /// </summary>
    /// <param name="sourcePath">
    /// The current isolated source-relative path.
    /// </param>
    /// <param name="targetDirectory">
    /// The isolated destination directory.
    /// </param>
    /// <param name="history">
    /// The authoritative history that receives the committed mutation.
    /// </param>
    /// <returns>
    /// The committed source identity, or a validation result describing why the operation is unavailable.
    /// </returns>
    [ScriptingApiIgnore]
    public AssetFileEntry MoveToDirectoryWithHistory(
        string sourcePath,
        string targetDirectory,
        IEditorHistory history
    ) {
        ArgumentNullException.ThrowIfNull(history);
        if (!TryPrepareMove(
            sourcePath,
            targetDirectory,
            validateEditor: true,
            out AssetEditorContext? context,
            out AssetEditor? editor,
            out string targetPath
        )
            || context is null
            || editor is null
        ) {
            throw new InvalidOperationException($"Asset '{sourcePath}' cannot be moved to '{targetDirectory}'.");
        }

        string normalizedSource = Normalize(sourcePath);
        EditorHistoryResult result = MoveAsset(editor, context, normalizedSource, targetPath);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
        var data = new AssetHistoryData(
            AssetHistoryOperationKind.Move,
            normalizedSource,
            targetPath,
            context.isDirectory,
            archive: []
        );
        try
        {
            history.RecordApplied(
                "Move Asset",
                new EditorHistoryChange(AssetHistoryKinds.SOURCE_OPERATION, EditorHistoryPayload.FromBytes(data.Encode()))
            );
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(exception, () => RequireMove(editor, context, targetPath, normalizedSource));
        }

        return m_pipeline.TryGetFileSystemEntry(
            AssetPath.Parse(targetPath),
            out AssetFileEntry moved
        ) ? moved : throw new InvalidOperationException($"Moved asset '{targetPath}' is unavailable after the transaction.");
    }

    /// <summary>
    /// Deletes a source with a recoverable archive and records the committed mutation.
    /// </summary>
    /// <param name="asset">
    /// The captured source metadata to validate and delete.
    /// </param>
    /// <param name="history">
    /// The authoritative History receiving this mutation.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool DeleteWithHistory(
        AssetEditorContext asset,
        IEditorHistory history
    ) {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(asset);
        byte[] archive = m_assetSourceArchive.Capture(m_pipeline, asset.relativePath, out bool isDirectory);
        if (!Delete(asset))
        {
            return false;
        }
        var data = new AssetHistoryData(
            AssetHistoryOperationKind.Delete,
            Normalize(asset.relativePath),
            string.Empty,
            isDirectory,
            archive
        );
        try
        {
            history.RecordApplied(
                "Delete Asset",
                new EditorHistoryChange(AssetHistoryKinds.SOURCE_OPERATION, EditorHistoryPayload.FromBytes(data.Encode()))
            );
        }
        catch (Exception exception)
        {
            RollbackAndRethrow(
                exception,
                () => m_assetSourceArchive.Restore(m_pipeline, Normalize(asset.relativePath), isDirectory, archive)
            );
        }

        return true;
    }

    /// <summary>
    /// Selects the current source identity without retaining an indexed entry across generations.
    /// </summary>
    /// <param name="relativePath">
    /// The isolated source-relative path to resolve.
    /// </param>
    [ScriptingApiIgnore]
    public void SelectPath(string relativePath)
    {
        object? target = m_pipeline.TryGetFileSystemEntry(AssetPath.Parse(relativePath), out AssetFileEntry entry) ? entry : null;
        m_interactions.SetSelection(target);
    }

    /// <summary>
    /// Creates identity-based drag data when the current extension permits dragging.
    /// </summary>
    /// <param name="context">
    /// The immutable metadata captured for this immediate source operation.
    /// </param>
    /// <param name="data">
    /// Receives identity-based drag data, or null when dragging is unavailable.
    /// </param>
    /// <returns>
    /// True when the request is accepted; otherwise false.
    /// </returns>
    [ScriptingApiIgnore]
    public bool TryCreateDragData(
        AssetEditorContext context,
        out EditorDragData? data
    ) {
        AssetEditor editor = m_editors.Resolve(context.assetType);
        if (!editor.CanStartDrag(context))
        {
            data = null;
            return false;
        }

        data = editor.CreateDragData(context);
        return data is not null;
    }

    /// <summary>
    /// Initializes this feature when its owning runtime becomes active.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStart(EditorContext context)
    {
        IEditorInteractionHost interactions = context.services.Get<IEditorInteractionHost>();
        AssetPipeline pipeline = context.services.Get<AssetPipeline>();
        PluginEnvironment plugins = context.services.Get<PluginEnvironment>();
        TypeCatalog types = context.services.Get<TypeCatalog>();
        LogRouter logs = context.services.Get<LogRouter>();
        m_interactions = interactions;
        m_pipeline = pipeline;
        m_plugins = plugins;
        m_log = logs.CreateLogger<AssetEditingModule>();
        m_editors = new AssetEditorRegistry(types);
        m_creations = new AssetCreationRegistry(types);
        ArgumentNullException.ThrowIfNull(context);
        m_context = context;
    }

    /// <summary>
    /// Stops this feature before its owning runtime releases the active generation.
    /// </summary>
    /// <param name="context">
    /// The context that supplies state and services for this operation.
    /// </param>
    protected override void OnStop(EditorContext context)
    {
        m_context = null;
        m_creations?.Dispose();
        m_editors?.Dispose();
    }

    internal IReadOnlyList<AssetLink> Links(
        string source,
        bool incoming
    ) {
        AssetPath path = AssetPath.Parse(source);
        if (!m_pipeline.TryGetFileSystemEntry(path, out AssetFileEntry entry) || entry.isDirectory)
        {
            throw new ArgumentException("Specify the indexed path of a source file.");
        }
        return m_pipeline.GetLinks(path, incoming);
    }

    internal bool Delete(AssetEditorContext context)
    {
        AssetEditor editor = m_editors.Resolve(context.assetType);
        AssetOperationValidation validation = editor.ValidateDelete(context);
        if (!validation.isValid)
        {
            m_log.Write(LogLevel.Warn, "Asset delete was rejected for '{0}': {1}", [context.relativePath, validation.message]);
            return false;
        }

        string path = context.relativePath;
        m_pipeline.Delete(AssetPath.Parse(path));
        try
        {
            editor.OnDeleted(context);
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Asset editor delete hook failed for '{0}': {1}", [path, exception]);
        }

        return true;
    }

    internal void MoveFromHistory(
        string sourcePath,
        string targetPath
    ) {
        if (!TryCreateContext(sourcePath, out AssetEditorContext? context) || context is null)
        {
            throw new InvalidOperationException($"Asset '{sourcePath}' is no longer available.");
        }
        AssetEditor editor = m_editors.Resolve(context.assetType);
        EditorHistoryResult result = MoveAsset(editor, context, sourcePath, targetPath);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
    }

    internal void DeleteFromHistory(string relativePath)
    {
        if (!TryCreateContext(relativePath, out AssetEditorContext? context) || context is null)
        {
            throw new InvalidOperationException($"Asset '{relativePath}' is no longer available.");
        }
        if (!Delete(context))
        {
            throw new InvalidOperationException($"Asset '{relativePath}' could not be deleted.");
        }
    }

    private AssetCreationMenuAttribute CreateMenu(AuthoringAssetTemplate template)
        => new(
            template.id,
            template.menuPath,
            template.extension,
            template.defaultName,
            template.groupOrder,
            template.itemOrder,
            template.separatorBeforeGroup
        ) { showInCreateMenu = template.showInCreateMenu };

    private AssetCreationMenuAttribute CreateMenu(AuthoringDataType type)
        => new(
            $"inno.data.{type.id:D}",
            $"Data/{type.name}",
            type.editor ? ".editor.iasset" : ".iasset",
            type.name[(type.name.LastIndexOf('.') + 1)..],
            groupOrder: 100
        );

    private AssetOperationValidation ValidateRename(
        AssetEditor editor,
        AssetEditorContext context,
        string sourcePath,
        string newName,
        bool validateEditor,
        out string targetPath
    ) {
        newName = newName.Trim();
        targetPath = string.Empty;
        if (string.IsNullOrEmpty(newName))
        {
            return AssetOperationValidation.Invalid("An asset name is required.");
        }
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || newName.Contains('/') || newName.Contains('\\'))
        {
            return AssetOperationValidation.Invalid("Asset names cannot contain path separators or invalid file-name characters.");
        }

        string renamedEntry = context.isDirectory ? newName : newName + Path.GetExtension(sourcePath);
        string parent = Normalize(Path.GetDirectoryName(sourcePath));
        targetPath = string.IsNullOrEmpty(parent) ? renamedEntry : $"{parent}/{renamedEntry}";
        if (!string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase)
            && m_pipeline.TryGetFileSystemEntry(AssetPath.Parse(targetPath), out _)
        ) {
            return AssetOperationValidation.Invalid($"Asset '{targetPath}' already exists.");
        }

        return validateEditor ? editor.ValidateRename(context, targetPath) : AssetOperationValidation.valid;
    }

    private bool TryPrepareMove(
        string sourcePath,
        string targetDirectory,
        bool validateEditor,
        out AssetEditorContext? context,
        out AssetEditor? editor,
        out string targetPath
    ) {
        context = null;
        editor = null;
        targetPath = string.Empty;
        string source = Normalize(sourcePath);
        string directory = Normalize(targetDirectory);
        AssetPath isolatedSource = AssetPath.Parse(source);
        AssetPath isolatedDirectory = AssetPath.Parse(directory);
        if (isolatedSource.source != AssetSourceID.project || isolatedDirectory.source != AssetSourceID.project)
        {
            return false;
        }

        EditorContext? editorContext = m_context;
        if (editorContext is null
            || string.IsNullOrEmpty(source)
            || !TryCreateContext(source, out context)
            || context is null
        ) {
            return false;
        }

        if (!string.IsNullOrEmpty(directory)
            && (!m_pipeline.TryGetFileSystemEntry(AssetPath.Parse(directory), out AssetFileEntry destination) || !destination.isDirectory)
        ) {
            return false;
        }

        string parent = Normalize(Path.GetDirectoryName(source));
        if (string.Equals(parent, directory, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (context.isDirectory
            && (string.Equals(source, directory, StringComparison.OrdinalIgnoreCase)
                || directory.StartsWith(source + "/", StringComparison.OrdinalIgnoreCase))
        ) {
            return false;
        }

        string name = Path.GetFileName(source);
        targetPath = string.IsNullOrEmpty(directory) ? name : $"{directory}/{name}";
        if (m_pipeline.TryGetFileSystemEntry(AssetPath.Parse(targetPath), out _))
        {
            return false;
        }
        editor = m_editors.Resolve(context.assetType);
        return !validateEditor || editor.ValidateRename(context, targetPath).isValid;
    }

    private EditorHistoryResult MoveAsset(
        AssetEditor editor,
        AssetEditorContext context,
        string sourcePath,
        string targetPath
    ) {
        m_pipeline.Move(AssetPath.Parse(sourcePath), AssetPath.Parse(targetPath));
        try
        {
            editor.OnRenamed(context, sourcePath, targetPath);
        }
        catch (Exception exception)
        {
            m_log.Write(LogLevel.Error, "Asset editor rename hook failed for '{0}': {1}", [targetPath, exception]);
        }

        return EditorHistoryResult.Success();
    }

    private void RequireMove(
        AssetEditor editor,
        AssetEditorContext context,
        string sourcePath,
        string targetPath
    ) {
        EditorHistoryResult result = MoveAsset(editor, context, sourcePath, targetPath);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
    }

    private static void RollbackAndRethrow(
        Exception failure,
        Action rollback
    ) {
        try
        {
            rollback();
        }
        catch (Exception rollbackException)
        {
            throw new AggregateException(
                "An Asset mutation could not be recorded and its compensation also failed.",
                failure,
                rollbackException
            );
        }

        ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static EditorValidationResult ToEditorValidation(AssetOperationValidation validation)
        => new(validation.isValid, validation.message);

    private static string Normalize(string? path) => string.IsNullOrWhiteSpace(path) ? string.Empty : path.Replace('\\', '/').Trim('/');

    private static EditorDragData CreateDefaultDragData(AssetFileEntry entry) => new(entry, entry.name);
}
