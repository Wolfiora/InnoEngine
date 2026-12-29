using System;
using System.Collections.Generic;
using System.IO;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Scene;
using Inno.Scripting.Execution;

namespace Inno.Editor.PlayMode;

internal sealed partial class EditorPreviewModule
{
    // Scene and Game share one bounded encoding of the current authoring set.
    private sealed class SceneCapture
    {
        private (EditorObjectReference target, ulong revision, SerializationSnapshot snapshot)[] m_sources = [];
        private ScriptExecutionSceneSet? m_content;
        private ulong m_history;
        private long m_nextCheck;

        internal ScriptExecutionSceneSet Read(
            IEditorSceneWorkspace workspace,
            IReadOnlyList<GameScene> scenes,
            Guid? active,
            ulong history
        ) {
            if (scenes.Count > ScriptExecutionSceneSet.SCENE_LIMIT)
            {
                throw new InvalidDataException("The document exceeds the scene count limit.");
            }
            if (m_content is not null && history == m_history && active == m_content.activeSceneID
                && Environment.TickCount64 < m_nextCheck && Matches(scenes)
            ) {
                return m_content;
            }
            var sources = new (EditorObjectReference, ulong, SerializationSnapshot)[scenes.Count];
            var payloads = new ReadOnlyMemory<byte>[scenes.Count];
            int remaining = ScriptExecutionSceneSet.SCENE_BYTES_LIMIT;
            bool changed = m_content is null || active != m_content.activeSceneID || scenes.Count != m_sources.Length;
            for (int index = 0; index < scenes.Count; index++)
            {
                GameScene scene = scenes[index];
                EditorObjectReference target = EditorObjectReference.Capture(scene);
                SerializationSnapshot? previous = index < m_sources.Length && m_sources[index].target == target
                                                  ? m_sources[index].snapshot
                                                  : null;
                SerializationSnapshot snapshot = workspace.CapturePreview(scene, previous);
                sources[index] = (target, scene.presentationRevision, snapshot);
                if (ReferenceEquals(previous, snapshot))
                {
                    payloads[index] = m_content!.scenes[index];
                }
                else
                {
                    payloads[index] = snapshot.ToArray(remaining);
                    changed = true;
                }
                remaining -= payloads[index].Length;
                if (remaining < 0) throw new InvalidDataException("The document exceeds the scene transfer limit.");
            }
            m_sources = sources;
            m_history = history;
            // Native properties can still change outside History. Revalidate values once for all consumers.
            m_nextCheck = Environment.TickCount64 + 200;
            if (changed) m_content = new ScriptExecutionSceneSet(active, payloads);
            return m_content!;
        }

        internal void Clear()
        {
            m_sources = [];
            m_content = null;
        }

        private bool Matches(IReadOnlyList<GameScene> scenes)
        {
            if (scenes.Count != m_sources.Length) return false;
            for (int index = 0; index < scenes.Count; index++)
            {
                if (scenes[index].presentationRevision != m_sources[index].revision
                    || EditorObjectReference.Capture(scenes[index]) != m_sources[index].target
                ) {
                    return false;
                }
            }
            return true;
        }
    }
}
