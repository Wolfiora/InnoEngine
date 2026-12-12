using System;
using System.Collections.Generic;
using System.IO;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Scene;

namespace Inno.Runtime;

public sealed partial class RuntimeSession
{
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
    /// <remarks>
    /// Call on the session owner before it starts advancing frames. Failure unloads scenes restored by this call.
    /// </remarks>
    public void RestoreSceneSet(
        IReadOnlyList<ReadOnlyMemory<byte>> payloads,
        Guid? activeSceneID,
        SerializationContext? context = null
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(payloads);
        using IDisposable admission = m_host.generations.AcquireRead("restore a runtime scene set");
        using IDisposable scope = EnterExecutionScope();
        if (scenes.loadedScenes.Count != 0)
        {
            throw new InvalidOperationException("Restoring a scene set requires an empty runtime world.");
        }
        context ??= (m_snapshotAssets is { } assets ? AssetSerializationContext.Create(assets) : SerializationContext.empty)
            .With(m_references);
        using SerializationGeneration serialization = m_host.serialization.CaptureGeneration();
        try
        {
            foreach (ReadOnlyMemory<byte> payload in payloads)
            {
                GameScene scene = serialization.Deserialize<GameScene>(payload.Span, context);
                scenes.LoadSceneAdditive(scene, makeActive: false);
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
}
