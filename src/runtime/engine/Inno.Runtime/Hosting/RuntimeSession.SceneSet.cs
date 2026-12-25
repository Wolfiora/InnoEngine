using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Inno.Assets;
using Inno.Core.Serialization;
using Inno.Scene;
using Inno.Scene.Components;

namespace Inno.Runtime;

public sealed partial class RuntimeSession
{
    private readonly AssetSerializationContext m_assetSerializationContext = new();
    private SerializationSnapshot[] m_playSnapshots = [];
    private SceneRecovery?[] m_playLayouts = [];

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
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        RuntimeSceneSnapshot snapshot = CaptureSceneSnapshot(maximumScenes, cancellationToken: cancellationToken);
        return (snapshot.activeSceneID, snapshot.Encode(maximumBytes, cancellationToken));
    }

    /// <summary>
    /// Freezes the ordered scene graphs between frames on the session owner. Encoding may run off-thread.
    /// </summary>
    /// <param name="maximumScenes">
    /// Maximum number of scenes to capture.
    /// </param>
    /// <param name="sameDeployment">
    /// Preserve live prefab instance state for recovery with identical artifacts.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels between scenes.
    /// </param>
    /// <returns>
    /// Immutable scene values independent of the session and its script generation.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The scene count exceeds the supplied limit.
    /// </exception>
    public RuntimeSceneSnapshot CaptureSceneSnapshot(
        int maximumScenes,
        bool sameDeployment = false,
        CancellationToken cancellationToken = default
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumScenes);
        cancellationToken.ThrowIfCancellationRequested();
        using IDisposable admission = m_host.generations.AcquireRead("capture a runtime scene set");
        using IDisposable scope = EnterExecutionScope();
        IReadOnlyList<GameScene> loaded = scenes.loadedScenes;
        if (loaded.Count > maximumScenes)
        {
            throw new InvalidDataException($"Cannot capture {loaded.Count} scenes. The limit is {maximumScenes}.");
        }
        bool play = options.kind == RuntimeSessionKind.Play;
        var frames = new SceneRecoveryFrame?[loaded.Count];
        var layouts = new SceneRecovery?[loaded.Count];
        var snapshots = new SerializationSnapshot[loaded.Count];
        SerializationContext context = CreateSceneSetContext();
        if (sameDeployment)
        {
            context = SceneRecovery.PreserveInstanceState(context);
        }
        for (int index = 0; index < loaded.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            SerializationSnapshot? previous = index < m_playSnapshots.Length ? m_playSnapshots[index] : null;
            if (previous is not null && m_playLayouts[index] is { } layout
                && layout.Capture(loaded[index], m_host.serialization, previous, sameDeployment) is { } frame
            ) {
                frames[index] = frame;
                layouts[index] = layout;
                snapshots[index] = previous;
                continue;
            }
            if (play)
            {
                layouts[index] = SceneRecovery.Bind(loaded[index]);
            }
            SerializationContext capture = previous is not null && m_playLayouts[index] is { } prior
                                           && m_host.serialization.CanProjectProperties(previous, typeof(Transform))
                                           ? context.With(prior).With(previous)
                                           : context;
            snapshots[index] = m_host.serialization.CaptureSnapshot(loaded[index], capture, previous);
        }
        cancellationToken.ThrowIfCancellationRequested();
        // These are hints for Core's next validated capture, never a committed recovery point.
        if (play)
        {
            m_playSnapshots = snapshots;
            m_playLayouts = layouts;
        }
        return new RuntimeSceneSnapshot(scenes.activeScene?.identity.persistentID, snapshots, frames);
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
        if (m_scenePreparation is not null)
        {
            throw new InvalidOperationException("Use the active scene preparation to restore its checkpoint.");
        }
        RestoreSceneSetCore(payloads, activeSceneID, context, initialize, []);
    }

    /// <summary>
    /// Suspends lifecycle callbacks while a new session accepts successive immutable scene checkpoints.
    /// </summary>
    /// <returns>
    /// The preparation lease. Dispose it on the session owner before the first simulation frame.
    /// </returns>
    /// <remarks>
    /// Use with an empty world. The lease owns scene restoration until released. Do not edit or advance the world
    /// while preparing it. Discard the candidate session if preparation fails.
    /// </remarks>
    public RuntimeScenePreparation BeginScenePreparation()
    {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        if (m_hasTicked || m_scenePreparation is not null || scenes.loadedScenes.Count != 0)
        {
            throw new InvalidOperationException("Scene preparation requires exclusive access to a new empty runtime world.");
        }
        m_scenePreparation = new RuntimeScenePreparation(this);
        return m_scenePreparation;
    }

    internal void EndScenePreparation() => m_scenePreparation = null;

    internal void RestoreSceneSetCore(
        IReadOnlyList<ReadOnlyMemory<byte>> payloads,
        Guid? activeSceneID,
        SerializationContext? context,
        Action<GameScene>? initialize,
        IReadOnlyList<(GameScene scene, ReadOnlyMemory<byte> payload)> previous,
        bool sameDeployment = false
    ) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        ArgumentNullException.ThrowIfNull(payloads);
        using IDisposable admission = m_host.generations.AcquireRead("restore a runtime scene set");
        using IDisposable scope = EnterExecutionScope();
        IReadOnlyList<GameScene> loaded = scenes.loadedScenes;
        if (loaded.Count != previous.Count)
        {
            throw new InvalidOperationException("The destination world does not match the scene preparation.");
        }
        for (int index = 0; index < loaded.Count; index++)
        {
            if (loaded[index] != previous[index].scene)
            {
                throw new InvalidOperationException("The prepared scenes changed outside restoration.");
            }
        }

        context ??= CreateSceneSetContext();
        if (sameDeployment)
        {
            context = SceneRecovery.PreserveInstanceState(context);
        }
        using SerializationGeneration serialization = m_host.serialization.CaptureGeneration();
        try
        {
            // Vacate all changed slots first so a moved scene or member can reclaim its persistent identity.
            for (int index = previous.Count - 1; index >= 0; index--)
            {
                if (index >= payloads.Count || !previous[index].payload.Equals(payloads[index]))
                {
                    _ = scenes.UnloadScene(previous[index].scene);
                }
            }
            for (int index = 0; index < payloads.Count; index++)
            {
                if (index < previous.Count && previous[index].payload.Equals(payloads[index]))
                {
                    continue;
                }
                GameScene scene = serialization.Deserialize<GameScene>(payloads[index].Span, context);
                scenes.LoadSceneAdditive(scene, makeActive: false, initialize: initialize);
                if (previous.Count != 0)
                {
                    scenes.SetSceneIndex(scene, index);
                }
            }
            if (activeSceneID is Guid id)
            {
                if (scenes.Find<GameScene>(id) is not { isLoaded: true } active)
                {
                    throw new InvalidDataException("The active scene identity is absent from the restored scene set.");
                }
                scenes.SetActiveScene(active);
            }
            else if (previous.Count != 0 && payloads.Count != 0)
            {
                scenes.SetActiveScene(scenes.loadedScenes[0]);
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
        => (m_snapshotAssets is { } assets ? m_assetSerializationContext.Create(assets) : SerializationContext.empty).With(m_references);
}
