using System;
using System.IO;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.IO;
using Inno.Editor.Interactions;

namespace Inno.Editor.Assets;

/// <summary>
/// Handles asset creation actions in the Editor file browser.
/// </summary>
public sealed partial class AssetEditingModule
{
    private readonly AtomicFile m_atomicFile = new();

    /// <summary>
    /// Creates a uniquely named directory and records its removal and restoration in shared History.
    /// </summary>
    /// <param name="parent">
    /// An existing writable source directory.
    /// </param>
    /// <returns>
    /// The indexed identity of the newly created directory.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The source is read-only, unavailable, or cannot retain the History entry.
    /// </exception>
    public AssetFileEntry CreateDirectory(AssetPath parent)
    {
        AssetSourceMount mount = m_pipeline.sourceMounts.SingleOrDefault(source => source.id == parent.source)
                                 ?? throw new InvalidOperationException("The asset source mount is unavailable.");
        if (mount.isReadOnly)
        {
            throw new InvalidOperationException("Installed asset sources are read-only.");
        }
        string prefix = parent.localPath.Length == 0 ? string.Empty : parent.localPath + "/";
        int suffix = 0;
        AssetPath candidate;
        do
        {
            string name = suffix == 0 ? "New Folder" : $"New Folder {suffix}";
            candidate = new AssetPath(parent.source, prefix + name);
            suffix++;
        }
        while (m_pipeline.TryGetFileSystemEntry(candidate, out _));
        m_pipeline.CreateDirectory(candidate);
        var data = new AssetHistoryData(
            AssetHistoryOperationKind.CreateDirectory,
            candidate.ToString(),
            string.Empty,
            true,
            []
        );
        using var change = new EditorHistoryChange(
            AssetHistoryKinds.SOURCE_OPERATION,
            EditorHistoryPayload.FromBytes(data.Encode())
        );
        try
        {
            m_interactions.history.RecordApplied("Create Folder", change);
        }
        catch (Exception failure)
        {
            RollbackAndRethrow(failure, () => m_pipeline.Delete(candidate));
        }

        return m_pipeline.TryGetFileSystemEntry(candidate, out AssetFileEntry entry)
               ? entry
               : throw new InvalidOperationException("The created directory was not indexed.");
    }

    /// <summary>
    /// Creates a native or ordinary-text asset source as one recoverable shared-history operation.
    /// </summary>
    /// <param name="path">
    /// A new file in an existing writable asset directory.
    /// </param>
    /// <param name="bytes">
    /// Complete source bytes supplied by the feature's native writer.
    /// </param>
    /// <returns>
    /// The indexed source identity, even when its first import reports a source error.
    /// </returns>
    /// <exception cref="IOException">
    /// The source already exists, has no existing parent, or cannot be installed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The source mount is unavailable/read-only or history cannot retain the change.
    /// </exception>
    public AssetFileEntry CreateSource(
        AssetPath path,
        ReadOnlySpan<byte> bytes
    ) {
        AssetSourceMount mount = m_pipeline.sourceMounts.SingleOrDefault(source => source.id == path.source)
                                 ?? throw new InvalidOperationException("The asset source mount is unavailable.");
        if (mount.isReadOnly)
        {
            throw new InvalidOperationException("Installed asset sources are read-only.");
        }
        string destination = mount.Resolve(path.localPath);
        if (!Directory.Exists(Path.GetDirectoryName(destination)))
        {
            throw new IOException("The asset's parent directory does not exist.");
        }
        if (File.Exists(destination + ".imeta"))
        {
            throw new IOException("The new asset path already has an identity sidecar.");
        }
        m_atomicFile.WriteAllBytes(destination, bytes, overwrite: false);
        try
        {
            _ = m_pipeline.Import(path);
            byte[] archive = m_assetSourceArchive.Capture(m_pipeline, path.ToString(), out bool isDirectory);
            var data = new AssetHistoryData(
                AssetHistoryOperationKind.CreateAsset,
                path.ToString(),
                string.Empty,
                isDirectory,
                archive
            );
            var change = new EditorHistoryChange(
                AssetHistoryKinds.SOURCE_OPERATION,
                EditorHistoryPayload.FromBytes(data.Encode())
            );
            try
            {
                m_interactions.history.RecordApplied("Create Asset", change);
            }
            catch
            {
                change.Dispose();
                throw;
            }
        }
        catch
        {
            m_pipeline.Delete(path);
            throw;
        }

        if (m_pipeline.TryGetFileSystemEntry(path, out AssetFileEntry entry))
        {
            return entry;
        }
        string reason = m_pipeline.TryGetInfo(path, out AssetInfo? info) && info is { diagnostics.Count: > 0 }
                        ? string.Join(Environment.NewLine, info.diagnostics)
                        : "The created asset was not indexed.";
        throw new InvalidOperationException($"Source '{path}' was saved. {reason}");
    }
}
