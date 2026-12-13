using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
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
    private readonly ScenePropertySerialization m_scenePropertySerialization = new();

    (Guid? activeSceneID, IReadOnlyList<ReadOnlyMemory<byte>> payloads) IEditorScenePlayMode.CaptureStartSceneSet(
        int maximumScenes,
        int maximumBytes,
        CancellationToken cancellationToken
    ) {
        EnsureAvailable();
        if (m_isPreparingPlayMode || m_playModeSession is not null)
        {
            throw new InvalidOperationException("An editor Play Mode scene session is already active.");
        }
        ArgumentOutOfRangeException.ThrowIfNegative(maximumScenes);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        m_isPreparingPlayMode = true;
        try
        {
            Refresh();
            return m_runtimeSession.CaptureSceneSet(maximumScenes, maximumBytes, cancellationToken);
        }
        finally
        {
            m_isPreparingPlayMode = false;
        }
    }

    IDisposable IEditorScenePlayMode.BeginPlayMode(
        RuntimeSession runtimeSession,
        Func<Guid, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? inspectObject
    ) {
        EnsureAvailable();
        ArgumentNullException.ThrowIfNull(runtimeSession);
        if (runtimeSession.options.kind != RuntimeSessionKind.Play)
        {
            throw new ArgumentException(
                "An editor Play Mode scene session requires a Play runtime session.",
                nameof(runtimeSession)
            );
        }
        SceneWorld runtimeWorld = runtimeSession.scenes;
        if (m_isPreparingPlayMode || m_playModeSession is not null)
        {
            throw new InvalidOperationException("An editor Play Mode scene session is already active.");
        }
        if (runtimeWorld.loadedScenes.Count != 0)
        {
            throw new InvalidOperationException("A Play Mode scene snapshot requires an empty runtime world.");
        }

        m_isPreparingPlayMode = true;
        try
        {
            Refresh();
            SceneDocumentSnapshot[] snapshots = m_runtimeSession.scenes.loadedScenes
                .Select(CaptureDocumentSnapshot)
                .OrderBy(static snapshot => snapshot.sceneIndex)
                .ToArray();
            Guid? activeSceneID = m_runtimeSession.scenes.activeScene?.identity.persistentID;
            Guid? selectedSceneObjectID = GetSelectedSceneObjectID();
            var session = new PlayModeLease(
                this,
                runtimeSession,
                snapshots,
                activeSceneID,
                selectedSceneObjectID,
                inspectObject,
                m_selection?.RegisterIdentityDomain(runtimeSession.identities)
            );
            try
            {
                MaterializeRuntimeSceneSet(session);
                m_playModeSession = session;
                if (selectedSceneObjectID is not null)
                {
                    RestoreSelection(selectedSceneObjectID);
                }
                return session;
            }
            catch (Exception startupFailure)
            {
                try
                {
                    session.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    throw new AggregateException(
                        "Play scene preparation and identity routing retirement failed.",
                        startupFailure,
                        cleanupFailure
                    );
                }
                throw;
            }
        }
        finally
        {
            m_isPreparingPlayMode = false;
        }
    }

    void IEditorScenePlayMode.RefreshPlayMode(
        IReadOnlyList<Guid> sceneIDs,
        Guid? activeSceneID,
        IReadOnlyList<ReadOnlyMemory<byte>> payloads
    ) {
        if (m_playModeSession?.inspectObject is null)
        {
            throw new InvalidOperationException("The remote Play presentation is unavailable.");
        }
        using IDisposable scope = EnterSceneExecutionScope();
        HashSet<Guid> retained = sceneIDs.ToHashSet();
        if (payloads.Count != sceneIDs.Count || retained.Count != sceneIDs.Count || retained.Contains(Guid.Empty)
            || activeSceneID is { } id && !retained.Contains(id)
        ) {
            throw new InvalidDataException("The Play hierarchy does not match the captured scene set.");
        }
        SerializationContext context = m_assetSerializationContext.Create(m_assets);
        foreach (GameScene scene in world.loadedScenes)
        {
            if (!retained.Contains(scene.identity.persistentID))
            {
                _ = world.UnloadScene(scene);
            }
        }
        for (int index = 0; index < sceneIDs.Count; index++)
        {
            ReadOnlySpan<byte> payload = payloads[index].Span;
            GameScene? scene = world.Find<GameScene>(sceneIDs[index]);
            if (scene is null)
            {
                scene = m_serialization.Deserialize<GameScene>(payload, context);
                world.LoadSceneAdditive(scene, makeActive: false);
            }
            else
            {
                world.RefreshPresentation(scene, payload, m_serialization, context);
            }
            world.SetSceneIndex(scene, index);
            if (scene.identity.persistentID == activeSceneID)
            {
                world.SetActiveScene(scene);
            }
        }
    }

    internal bool IsDetachedPlayTarget(EngineObject target)
        => target is MissingGameComponent or MissingGameSystem
           && m_playModeSession?.inspectObject is not null
           && world.Find<EngineObject>(target.identity.persistentID) == target;

    internal IReadOnlyList<SerializationPropertySnapshot> ReadDetachedPlayProperties(EngineObject target)
        => m_serialization.DecodePropertySnapshots(InspectDetached(target, default).Span);

    internal ReadOnlyMemory<byte> InspectDetached(
        EngineObject target,
        ReadOnlyMemory<byte> changes
    ) {
        if (!IsDetachedPlayTarget(target))
        {
            throw new InvalidOperationException("The detached target has left the current Play world.");
        }
        return m_playModeSession!.inspectObject!(target.identity.persistentID, changes);
    }

    internal void RefreshPlayProperties(EngineObject target)
    {
        if (m_playModeSession?.inspectObject is not { } inspect
            || world.Find<EngineObject>(target.identity.persistentID) != target
        ) {
            return;
        }
        ReadOnlyMemory<byte> properties = inspect(target.identity.persistentID, default);
        if (target is MissingGameComponent component)
        {
            component.ReplaceSerializedState(properties.Span);
            return;
        }
        if (target is MissingGameSystem system)
        {
            system.ReplaceSerializedState(properties.Span);
            return;
        }
        SerializationPropertyRestoreResult result = m_scenePropertySerialization.RestoreProperties(
            target,
            properties.Span,
            m_serialization,
            m_assets,
            SerializationPropertyRestoreMode.CollectFailures
        );
        if (!result.success)
        {
            throw new InvalidOperationException("The Play properties cannot be represented by the current Inspector.");
        }
    }

    internal void PublishPlayProperties(
        EngineObject target,
        IEnumerable<string> names,
        IReadOnlyList<SerializationPropertySnapshot>? snapshots = null
    ) {
        if (m_playModeSession?.inspectObject is not { } inspect)
        {
            return;
        }
        HashSet<string> changed = names.ToHashSet(StringComparer.Ordinal);
        snapshots ??= m_scenePropertySerialization.CapturePropertySnapshots(target, m_serialization, m_assets);
        SerializationPropertySnapshot[] values = snapshots
            .Where(snapshot => changed.Contains(snapshot.name))
            .ToArray();
        if (changed.Count != values.Length)
        {
            throw new InvalidOperationException("The Play property selection is no longer available.");
        }
        inspect(target.identity.persistentID, m_serialization.EncodePropertySnapshots(values));
    }

    private void ReleasePlayModeLease(PlayModeLease session)
    {
        if (!ReferenceEquals(m_playModeSession, session))
        {
            return;
        }
        object? runtimeSelection = m_selection?.selectedTarget;
        Guid? runtimeSelectionID = runtimeSelection is EngineObject { isDestroyed: false } selected
                                   ? selected.identity.persistentID
                                   : null;
        m_playModeSession = null;
        Guid? editSelectionID = runtimeSelectionID is Guid currentID
                                && m_runtimeSession.scenes.Find<EngineObject>(currentID) is not null
                                ? currentID
                                : session.editSelectionID;
        try
        {
            if (runtimeSelection is EngineObject || runtimeSelection is null && session.editSelectionID is not null)
            {
                RestoreSelection(editSelectionID, selectActiveSceneWhenMissing: false);
            }
        }
        catch
        {
            m_playModeSession = session;
            throw;
        }
    }

    private void MaterializeRuntimeSceneSet(PlayModeLease session)
    {
        try
        {
            session.runtimeSession.RestoreSceneSet(
                session.snapshots.Select(static snapshot => (ReadOnlyMemory<byte>)snapshot.payload).ToArray(),
                session.activeSceneID,
                m_assetSerializationContext.Create(m_assets)
            );
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "The Play Mode start snapshot could not be materialized in its isolated runtime world.",
                exception
            );
        }
    }

    private sealed class PlayModeLease(
        EditorSceneWorkspace workspace,
        RuntimeSession playSession,
        SceneDocumentSnapshot[] sceneSnapshots,
        Guid? activeScene,
        Guid? selectedSceneObject,
        Func<Guid, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? inspector,
        IDisposable? identityDomain
    ) : IDisposable
    {
        private readonly Dictionary<Guid, SceneDocumentSnapshot> m_snapshotBySceneID = sceneSnapshots.ToDictionary(
            static snapshot => snapshot.sceneID
        );

        private bool m_disposed;

        /// <summary>
        /// Releases the resources owned by this instance.
        /// </summary>
        public void Dispose()
        {
            if (m_disposed)
            {
                return;
            }
            workspace.ReleasePlayModeLease(this);
            identityDomain?.Dispose();
            m_disposed = true;
        }

        internal IReadOnlyList<SceneDocumentSnapshot> snapshots { get; } = sceneSnapshots;

        internal Guid? activeSceneID { get; } = activeScene;

        internal Guid? editSelectionID { get; } = selectedSceneObject;

        internal RuntimeSession runtimeSession { get; } = playSession;

        internal Func<Guid, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>>? inspectObject { get; } = inspector;

        internal SceneWorld runtimeWorld => runtimeSession.scenes;

        internal void Capture(EditorState state)
        {
            state.Set(
                "openScenes",
                sceneSnapshots
                    .Select(static snapshot => snapshot.sourcePath)
                    .Where(static path => !string.IsNullOrEmpty(path))
                    .ToArray()
            );
            string activePath = activeSceneID is Guid activeID
                                && m_snapshotBySceneID.TryGetValue(activeID, out SceneDocumentSnapshot? active)
                                ? active.sourcePath
                                : string.Empty;
            state.Set("activeScene", activePath);
        }

        internal bool TryGetSnapshot(
            Guid sceneID,
            out SceneDocumentSnapshot snapshot
        ) => m_snapshotBySceneID.TryGetValue(sceneID, out snapshot!);
    }
}
