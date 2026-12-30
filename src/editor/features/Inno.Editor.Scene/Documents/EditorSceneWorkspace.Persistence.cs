using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Identity;
using Inno.Core.Logging;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Interactions;
using Inno.Extensibility.Modules;
using Inno.Extensibility.Reload;
using Inno.Extensibility.Types;
using Inno.References;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Editor.Scene;

internal sealed partial class EditorSceneWorkspace
{
    /// <inheritdoc/>
    public SerializationSnapshot CapturePreview(
        GameScene scene,
        SerializationSnapshot? previous
    ) {
        EnsureAvailable();
        EnsureAuthoringScene(scene);
        // Document rendering mirrors live instances. Computing authoring overrides here would also mutate the document.
        SerializationContext context = SceneRecovery.PreserveInstanceState(m_assetSerializationContext.Create(m_assets));
        return m_serialization.CaptureSnapshot(scene, context, previous);
    }

    /// <summary>
    /// Gets whether a scene contains unsaved serialized changes.
    /// </summary>
    /// <param name="scene">
    /// Scene to inspect.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the scene has no source path or differs from its saved baseline.
    /// </returns>
    public bool IsDirty(GameScene scene)
    {
        EnsureAvailable();
        ArgumentNullException.ThrowIfNull(scene);
        if (m_playModeSession is not null)
        {
            if (m_runtimeSession.scenes.loadedScenes.Contains(scene))
            {
                return !m_store.documents.TryGetValue(scene.identity.persistentID, out SceneDocument? source)
                       || string.IsNullOrEmpty(source.sourcePath) || source.isDirty;
            }
            EnsureAuthoringScene(scene);
            return false;
        }
        ApplyPendingSourceChanges();
        SceneDocument document = GetOrCreateDocument(scene);
        try
        {
            if (!SynchronizeSource(scene, document))
            {
                return true;
            }
        }
        catch (Exception exception)
        {
            document.isDirty = true;
            if (m_diagnostics.PublishSynchronizationFailure(scene, exception))
            {
                m_log.Write(LogLevel.Error, "Scene document synchronization failed: {0}", [exception]);
            }
            return true;
        }
        if (string.IsNullOrEmpty(document.sourcePath))
        {
            return true;
        }
        if (!string.Equals(scene.name, GetAssetName(document.sourcePath), StringComparison.Ordinal))
        {
            document.isDirty = true;
            return true;
        }

        long now = Stopwatch.GetTimestamp();
        if (now < document.nextRefreshTimestamp)
        {
            return document.isDirty;
        }

        document.nextRefreshTimestamp = now + (long)(Stopwatch.Frequency * DIRTY_REFRESH_SECONDS);
        try
        {
            document.isDirty = HasSerializedChanges(scene, document);
            m_diagnostics.ResolveDirtyCheck(scene.identity.persistentID);
        }
        catch (Exception exception)
        {
            document.isDirty = true;
            if (m_diagnostics.PublishDirtyCheckFailure(scene, exception))
            {
                m_log.Write(LogLevel.Error, "Scene dirty check failed: {0}", [exception]);
            }
        }
        return document.isDirty;
    }

    /// <summary>
    /// Saves a scene to its existing path or creates a scene asset in the requested directory.
    /// </summary>
    /// <param name="scene">
    /// Scene to save.
    /// </param>
    /// <param name="currentDirectory">
    /// Fallback asset directory for a new scene.
    /// </param>
    /// <returns>
    /// The saved source-relative path.
    /// </returns>
    public string Save(
        GameScene scene,
        string currentDirectory
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        EnsureCanPersist();
        SceneDocument document = GetOrCreateDocument(scene);
        EnsureEditable(scene);
        string relativePath;
        if (string.IsNullOrEmpty(document.sourcePath))
        {
            relativePath = CreateUniquePath(currentDirectory, scene.name, SCENE_EXTENSION);
        }
        else
        {
            relativePath = RenameSceneSourceIfNeeded(scene, document);
        }
        SaveSceneAtPath(scene, relativePath);
        return relativePath;
    }

    /// <summary>
    /// Saves a scene as an asset in the requested directory and makes that path its document path.
    /// </summary>
    /// <param name="scene">
    /// Scene to save.
    /// </param>
    /// <param name="currentDirectory">
    /// Target asset directory.
    /// </param>
    /// <returns>
    /// The saved source-relative path.
    /// </returns>
    public string SaveToDirectory(
        GameScene scene,
        string currentDirectory
    ) {
        ArgumentNullException.ThrowIfNull(scene);
        EnsureCanPersist();
        SceneDocument document = GetOrCreateDocument(scene);
        EnsureEditable(scene);
        string currentPath = document.sourcePath;
        string currentParent = NormalizePath(Path.GetDirectoryName(currentPath));
        string targetDirectory = NormalizePath(currentDirectory);
        string relativePath;
        if (!string.IsNullOrEmpty(currentPath)
            && string.Equals(currentParent, targetDirectory, StringComparison.Ordinal)
        ) {
            relativePath = RenameSceneSourceIfNeeded(scene, document);
        }
        else
        {
            relativePath = CreateUniquePath(targetDirectory, scene.name, SCENE_EXTENSION);
        }
        SaveSceneAtPath(scene, relativePath);
        return relativePath;
    }

    /// <summary>
    /// Captures a game object subtree as a prefab in the requested directory.
    /// </summary>
    /// <param name="gameObject">
    /// Prefab root.
    /// </param>
    /// <param name="currentDirectory">
    /// Target asset directory.
    /// </param>
    /// <returns>
    /// The saved source-relative path.
    /// </returns>
    public string SavePrefab(
        GameObject gameObject,
        string currentDirectory
    ) {
        ArgumentNullException.ThrowIfNull(gameObject);
        EnsureCanPersist();
        EnsureEditable(gameObject.scene);
        string relativePath = CreateUniquePath(currentDirectory, gameObject.name, PREFAB_EXTENSION);
        if (!m_assets.Save(AssetPath.Project(relativePath), PrefabAsset.Capture(gameObject, m_serialization, m_assets)))
        {
            throw new InvalidOperationException($"No asset importer could save prefab '{relativePath}'.");
        }
        return relativePath;
    }

    /// <summary>
    /// Determines whether a source path names an existing writable prefab.
    /// </summary>
    /// <param name="prefabPath">
    /// Source-relative prefab path.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the prefab can be replaced in place.
    /// </returns>
    public bool CanOverwritePrefab(string prefabPath)
    {
        if (!canPersist || string.IsNullOrWhiteSpace(prefabPath))
        {
            return false;
        }
        string relativePath = NormalizePath(prefabPath);
        return relativePath.EndsWith(PREFAB_EXTENSION, StringComparison.OrdinalIgnoreCase)
               && m_assets.TryGetFileSystemEntry(AssetPath.Parse(relativePath), out AssetFileEntry entry)
               && !entry.isDirectory
               && !entry.isReadOnly;
    }

    /// <summary>
    /// Replaces an existing prefab's content with one object subtree.
    /// </summary>
    /// <param name="gameObject">
    /// New prefab root.
    /// </param>
    /// <param name="prefabPath">
    /// Source-relative path of the existing prefab.
    /// </param>
    /// <returns>
    /// The normalized source-relative path.
    /// </returns>
    public string OverwritePrefab(
        GameObject gameObject,
        string prefabPath
    ) {
        ArgumentNullException.ThrowIfNull(gameObject);
        EnsureCanPersist();
        EnsureEditable(gameObject.scene);
        if (!CanOverwritePrefab(prefabPath))
        {
            throw new InvalidOperationException($"'{prefabPath}' is not an existing writable prefab source.");
        }
        string relativePath = NormalizePath(prefabPath);
        if (!m_assets.Save(AssetPath.Parse(relativePath), PrefabAsset.Capture(gameObject, m_serialization, m_assets)))
        {
            throw new InvalidOperationException($"No asset importer could save prefab '{relativePath}'.");
        }
        return relativePath;
    }

    /// <summary>
    /// Opens a scene asset additively as the active editor scene.
    /// </summary>
    /// <param name="relativePath">
    /// Scene asset source-relative path.
    /// </param>
    /// <returns>
    /// The existing loaded instance or the newly loaded scene.
    /// </returns>
    public GameScene Open(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        EnsureCanPersist();
        string normalizedPath = NormalizePath(relativePath);
        SceneDocument? existing = m_store.documents.Values.FirstOrDefault(document => (
            document.scene.isLoaded
            && !document.scene.isDestroyed
            && string.Equals(document.sourcePath, normalizedPath, StringComparison.OrdinalIgnoreCase)
        ));
        if (existing is not null)
        {
            m_runtimeSession.scenes.SetActiveScene(existing.scene);
            return existing.scene;
        }

        SceneAsset asset = m_assets.Load<SceneAsset>(AssetPath.Parse(normalizedPath));
        GameScene scene = asset.Restore(m_serialization, m_assets);
        scene.name = GetAssetName(normalizedPath);
        byte[] savedHash = ComputeSceneHash(scene);
        m_runtimeSession.scenes.LoadSceneAdditive(scene);
        m_store.documents.Add(
            scene.identity.persistentID,
            new SceneDocument(scene, normalizedPath, asset.identity.persistentID, savedHash)
        );
        return scene;
    }

    /// <summary>
    /// Tries to get the current source-relative asset path of a saved scene.
    /// </summary>
    /// <param name="scene">
    /// Scene whose document path is requested.
    /// </param>
    /// <param name="relativePath">
    /// The saved source path when available.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the scene is backed by a scene asset.
    /// </returns>
    public bool TryGetSourcePath(
        GameScene scene,
        out string relativePath
    ) {
        EnsureAvailable();
        ArgumentNullException.ThrowIfNull(scene);
        EnsureAuthoringScene(scene);
        SceneDocument document = GetOrCreateDocument(scene);
        try
        {
            SynchronizeSource(scene, document);
        }
        catch (Exception)
        {
            // The source could not be synchronized. The document stays dirty.
            document.isDirty = true;
        }
        relativePath = document.sourcePath;
        return !string.IsNullOrEmpty(relativePath);
    }

    private void SaveSceneAtPath(
        GameScene scene,
        string relativePath
    ) {
        SceneDocument document = GetOrCreateDocument(scene);
        if (document.sourceAssetID != Guid.Empty
            && string.Equals(document.sourcePath, relativePath, StringComparison.Ordinal) && !SynchronizeSource(scene, document)
        ) {
            throw new InvalidOperationException(
                $"Scene source '{relativePath}' is unavailable. Restore its source or explicitly save to another directory."
            );
        }
        scene.name = GetAssetName(relativePath);
        bool exists = m_assets.TryLoad(AssetPath.Parse(relativePath), out SceneAsset? sceneAsset);
        sceneAsset ??= new SceneAsset();
        sceneAsset.CaptureFrom(scene, m_serialization, m_assets);
        bool saved = exists
                     ? m_assets.Save(sceneAsset)
                     : m_assets.Save(AssetPath.Parse(relativePath), sceneAsset);
        if (!saved)
        {
            throw new InvalidOperationException($"No asset importer could save scene '{relativePath}'.");
        }

        byte[] savedHash = ComputeSceneHash(scene);
        document.sourcePath = relativePath;
        document.sourceAssetID = sceneAsset.identity.persistentID;
        document.savedHash = savedHash;
        document.isDirty = false;
        document.nextRefreshTimestamp = Stopwatch.GetTimestamp()
                                        + (long)(Stopwatch.Frequency * DIRTY_REFRESH_SECONDS);
    }

    private SceneDocument GetOrCreateDocument(GameScene scene)
    {
        Guid sceneID = scene.identity.persistentID;
        if (m_store.documents.TryGetValue(sceneID, out SceneDocument? document))
        {
            document.scene = scene;
            return document;
        }
        document = new SceneDocument(scene, string.Empty, Guid.Empty, []);
        m_store.documents.Add(sceneID, document);
        return document;
    }

    private void EnsureCanPersist()
    {
        if (!canPersist)
        {
            throw new InvalidOperationException(
                "Scene and prefab persistence is unavailable while preparing or presenting Play."
            );
        }
    }

    private byte[] ComputeSceneHash(
        GameScene scene,
        SceneDocument? document = null
    ) {
        var dependencies = new AssetDependencyCollection(includeLastKnownPaths: false);
        SerializationContext context = m_assetSerializationContext.Create(m_assets, dependencies);
        SerializationSnapshot captured = m_serialization.CaptureSnapshot(scene, context, document?.observedSnapshot);
        if (document is not null && ReferenceEquals(captured, document.observedSnapshot))
        {
            return document.observedHash!;
        }
        using SHA256 algorithm = SHA256.Create();
        using (var digest = new CryptoStream(Stream.Null, algorithm, CryptoStreamMode.Write, leaveOpen: true))
        using (var output = new BufferedStream(digest, 64 * 1024))
        {
            captured.WriteTo(output);
        }
        byte[] hash = algorithm.Hash ?? throw new InvalidOperationException("Scene content hashing did not complete.");
        if (document is not null)
        {
            document.observedSnapshot = captured;
            document.observedHash = hash;
        }
        return hash;
    }

    private bool HasSerializedChanges(
        GameScene scene,
        SceneDocument document
    ) => !ComputeSceneHash(scene, document).AsSpan().SequenceEqual(document.savedHash);

    private string CreateUniquePath(
        string directory,
        string name,
        string extension
    ) {
        directory = NormalizePath(directory);
        string fileName = SanitizeFileName(name);
        string candidate = Combine(directory, fileName + extension);
        for (int suffix = 1; m_assets.TryGetFileSystemEntry(AssetPath.Parse(candidate), out _); suffix++)
        {
            candidate = Combine(directory, $"{fileName} {suffix}{extension}");
        }
        return candidate;
    }

    private static string CreateUniqueSceneName(IReadOnlyList<GameScene> scenes)
    {
        const string BASE_NAME = "Untitled Scene";
        HashSet<string> names = scenes.Select(static scene => scene.name).ToHashSet(StringComparer.Ordinal);
        if (!names.Contains(BASE_NAME))
        {
            return BASE_NAME;
        }
        for (int suffix = 1; ; suffix++)
        {
            string candidate = $"{BASE_NAME} {suffix}";
            if (!names.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static string GetAssetName(string relativePath)
    {
        string name = Path.GetFileNameWithoutExtension(relativePath);
        return string.IsNullOrWhiteSpace(name) ? "Untitled" : name;
    }

    private static string SanitizeFileName(string value)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sanitized = new string(
            (value ?? string.Empty)
                .Trim()
                .Select(character => invalid.Contains(character) ? '_' : character)
                .ToArray()
        );
        return string.IsNullOrWhiteSpace(sanitized) ? "Untitled" : sanitized;
    }

    private static string Combine(
        string directory,
        string fileName
    ) => string.IsNullOrEmpty(directory) ? fileName : $"{directory}/{fileName}";

    private static string NormalizePath(string? path)
        => string.IsNullOrWhiteSpace(path)
           ? string.Empty
           : path.Replace('\\', '/').Trim('/');

    internal sealed class SceneDocument(
        GameScene scene,
        string sourcePath,
        Guid sourceAssetID,
        byte[] savedHash
    ) {
        internal SerializationSnapshot? observedSnapshot;
        internal byte[]? observedHash;

        /// <summary>
        /// The scene value used as part of this type's public representation.
        /// </summary>
        public GameScene scene = scene;

        /// <summary>
        /// The source path value used as part of this type's public representation.
        /// </summary>
        public string sourcePath = sourcePath;

        /// <summary>
        /// The source asset id value used as part of this type's public representation.
        /// </summary>
        public Guid sourceAssetID = sourceAssetID;

        /// <summary>
        /// The saved hash value used as part of this type's public representation.
        /// </summary>
        public byte[] savedHash = savedHash;

        /// <summary>
        /// The is dirty value used as part of this type's public representation.
        /// </summary>
        public bool isDirty;

        /// <summary>
        /// The next refresh timestamp value used as part of this type's public representation.
        /// </summary>
        public long nextRefreshTimestamp;
    }
}
