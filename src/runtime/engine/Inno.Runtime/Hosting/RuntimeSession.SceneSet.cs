using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Runtime;

public sealed partial class RuntimeSession
{
    /// <summary>
    /// Captures the loaded scene graphs on the session owner between simulation frames.
    /// </summary>
    /// <param name="maximumScenes">
    /// Maximum number of scenes in the capture.
    /// </param>
    /// <param name="maximumBytes">
    /// Maximum combined encoded size of the captured scenes.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels between scene captures.
    /// </param>
    /// <returns>
    /// Detached scene payloads in load order and the persistent active scene identity.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The scene set exceeds the capture budget.
    /// </exception>
    public (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) CaptureSceneSet(
        int maximumScenes,
        int maximumBytes,
        CancellationToken cancellationToken = default
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumScenes);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        using IDisposable admission = m_host.generations.AcquireRead("capture a runtime scene set");
        using IDisposable scope = EnterExecutionScope();
        IReadOnlyList<GameScene> loaded = scenes.loadedScenes;
        if (loaded.Count > maximumScenes)
        {
            throw new InvalidDataException("The runtime scene set exceeds its scene budget.");
        }
        var captured = new ReadOnlyMemory<byte>[loaded.Count];
        SerializationContext context = CreateSceneSetContext();
        for (int index = 0; index < loaded.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            byte[] bytes = m_host.serialization.CaptureSnapshot(loaded[index], context).ToArray(maximumBytes);
            captured[index] = bytes;
            maximumBytes -= bytes.Length;
        }
        return (scenes.activeScene?.identity.persistentID, captured);
    }

    /// <summary>
    /// Restores detached scene payloads into this session's empty world using its published type generation.
    /// </summary>
    /// <param name="payloads">
    /// Serialized scene graphs in hierarchy order. The caller retains the payloads through completion.
    /// </param>
    /// <param name="activeSceneID">
    /// The persistent identity of a scene in the payload set, or null to keep the first restored scene active.
    /// </param>
    /// <param name="context">
    /// The destination owner's serialization services, or null to resolve references through this session.
    /// </param>
    /// <param name="initialize">
    /// Optional callback to configure each restored scene inside this session before scene activation.
    /// </param>
    /// <remarks>
    /// Call on the session owner before it starts advancing frames. Failure unloads scenes restored by this call.
    /// </remarks>
    public void RestoreSceneSet(
        IReadOnlyList<ReadOnlyMemory<byte>> payloads,
        Guid? activeSceneID,
        SerializationContext? context = null,
        Action<GameScene>? initialize = null
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(payloads);
        using IDisposable admission = m_host.generations.AcquireRead("restore a runtime scene set");
        using IDisposable scope = EnterExecutionScope();
        if (scenes.loadedScenes.Count != 0)
        {
            throw new InvalidOperationException("Restoring a scene set requires an empty runtime world.");
        }
        context ??= CreateSceneSetContext();
        using SerializationGeneration serialization = m_host.serialization.CaptureGeneration();
        try
        {
            foreach (ReadOnlyMemory<byte> payload in payloads)
            {
                GameScene scene = serialization.Deserialize<GameScene>(payload.Span, context);
                scenes.LoadSceneAdditive(scene, makeActive: false, initialize: initialize);
            }
            if (activeSceneID is Guid id)
            {
                if (scenes.Find<GameScene>(id) is not { isLoaded: true } active)
                {
                    throw new InvalidDataException("The active scene identity is absent from the restored scene set.");
                }
                scenes.SetActiveScene(active);
            }
        }
        catch (Exception failure)
        {
            try
            {
                scenes.UnloadAllScenes();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException("Runtime scene restoration and partial state retirement failed.", failure, cleanupFailure);
            }
            throw;
        }
    }

    private SerializationContext CreateSceneSetContext()
        => (m_snapshotAssets is { } assets ? AssetSerializationContext.Create(assets) : SerializationContext.empty).With(m_references);
}
