using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Inno.Editor.Interactions;
using Inno.Scripting.Reload;

namespace Inno.Editor.Scene;

public sealed partial class SceneEdits
{
    private ScriptAuthoringSession? m_clientSession;
    private long? m_clientRevision;
    private Task<byte[]>? m_clientReply;
    private SceneSelectionMatch? m_pendingRead;
    private EditorEditGesture? m_clientGesture;
    private Guid m_gestureID;
    private Guid m_requestGesture;

    private void AdvanceInteractions()
    {
        ScriptAuthoringSession? session = authoring;
        if (session != m_clientSession || session?.revision != m_clientRevision)
        {
            RetireInteractions();
            m_clientSession = session;
            m_clientRevision = session?.revision;
        }
        if (session is null || m_clientRevision is not long generation) return;
        if (m_clientReply is null && session.TakeInteraction(generation) is { } bytes)
        {
            m_requestGesture = Guid.Empty;
            try
            {
                SceneCall call = JsonSerializer.Deserialize<SceneCall>(bytes) ?? throw new InvalidDataException("Empty Scene interaction.");
                m_requestGesture = call.gesture;
                m_pendingRead = call.id == "scene/properties" ? call.selection : null;
                m_clientReply = DispatchAsync(call);
            }
            catch (Exception failure)
            {
                FailInteraction(session, generation, failure.Message);
                return;
            }
        }
        if (m_clientReply is not { IsCompleted: true } reply) return;
        m_clientReply = null;
        try
        {
            byte[] result = reply.GetAwaiter().GetResult();
            if (m_pendingRead is { } selection)
            {
                m_pendingRead = null;
                ValidateSelection(selection);
            }
            if (result.Length > 8_388_608)
            {
                throw new InvalidDataException("The requested Scene page is too large. Reduce the page size.");
            }
            session.CompleteInteraction(generation, result);
        }
        catch (Exception failure)
        {
            FailInteraction(session, generation, failure.Message);
        }
    }

    private void RetireInteractions()
    {
        m_clientSession = null;
        m_pendingRead = null;
        m_clientRevision = null;
        m_clientReply = null;
        ReleaseGesture();
    }

    private void FailInteraction(
        ScriptAuthoringSession session,
        long generation,
        string message
    ) {
        if (m_requestGesture == m_gestureID) ReleaseGesture();
        session.CompleteInteraction(generation, JsonSerializer.SerializeToUtf8Bytes(message));
    }

    private void ReleaseGesture()
    {
        m_clientGesture?.Dispose();
        m_clientGesture = null;
        m_gestureID = Guid.Empty;
    }

    private void ValidateSelection(SceneSelectionMatch selection)
    {
        (SceneObjectSnapshot component, ulong version) current = m_queries.GetSelectedComponent(selection.component.typeID);
        SceneNode expected = selection.component;
        if (selection.version != current.version || expected.reference != SceneTarget.Capture(current.component.reference)
            || expected.scene != SceneTarget.Capture(current.component.scene)
            || expected.hierarchyRevision != current.component.hierarchyRevision
        ) {
            throw new InvalidOperationException("The selected component changed. Read the selection again.");
        }
    }

    private Task<byte[]> DispatchAsync(SceneCall call)
    {
        if (call.id == SceneCall.SELECTED_COMPONENT)
        {
            (SceneObjectSnapshot component, ulong version) selected = m_queries.GetSelectedComponent(Guid.Parse(call.argument!));
            var match = new SceneSelectionMatch(CaptureNode(selected.component), selected.version);
            return Task.FromResult(JsonSerializer.SerializeToUtf8Bytes(match));
        }
        if (call.selection is { } selection)
        {
            if (call.targets.Length != 1 || call.targets[0] != selection.component.reference)
            {
                throw new InvalidOperationException("Expected the sampled component target.");
            }
            ValidateSelection(selection);
        }
        if (call.targets.Length > 1000) throw new ArgumentException("Too many Scene targets.");
        var targets = new EditorObjectReference[call.targets.Length];
        for (int index = 0; index < targets.Length; index++)
        {
            SceneTarget item = call.targets[index];
            if (!m_interactions.TryResolveObjectReference(item.domain, item.runtimeID, item.persistentID, out targets[index]))
            {
                throw new InvalidOperationException("The exact Scene target has retired.");
            }
        }
        if (call.id is "scene/authoring-scenes" or "scene/scenes" or "scene/objects" or "scene/components" or "scene/systems"
            or "scene/properties" or "scene/types" or "scene/assets"
        ) {
            var query = new EditorQueryRequest(call.id, targets, call.argument, call.offset, call.count);
            return CaptureAsync(m_interactions.CaptureQuery(query));
        }
        if (call.id is SceneCall.COMMIT or SceneCall.CANCEL)
        {
            if (m_clientGesture is null || call.gesture != m_gestureID)
            {
                throw new InvalidOperationException("The Scene gesture is no longer active.");
            }
            EditorActionResult result = call.id == SceneCall.COMMIT ? m_clientGesture.Commit() : m_clientGesture.Cancel();
            ReleaseGesture();
            return ReceiptAsync(result);
        }
        if (call.id is not (SceneActionIDs.CREATE_SCENE
                            or SceneActionIDs.UNLOAD_SCENE
                            or SceneActionIDs.SET_ACTIVE_SCENE
                            or SceneActionIDs.LOAD_SCENE_ASSET
                            or SceneActionIDs.INSTANTIATE_PREFAB_ASSET
                            or SceneActionIDs.CREATE_GAME_OBJECT
                            or SceneActionIDs.DELETE_GAME_OBJECT
                            or SceneActionIDs.DUPLICATE_GAME_OBJECT
                            or SceneActionIDs.COPY_COMPONENT_VALUES
                            or SceneActionIDs.RENAME
                            or SceneActionIDs.SET_ENABLED
                            or SceneActionIDs.SET_OBJECT_TAG
                            or SceneActionIDs.SET_OBJECT_LAYER
                            or SceneActionIDs.SET_TRANSFORM
                            or SceneActionIDs.MOVE_GAME_OBJECTS
                            or SceneActionIDs.ADD_COMPONENT
                            or SceneActionIDs.ADD_SYSTEM
                            or SceneActionIDs.REMOVE_COMPONENT
                            or SceneActionIDs.REMOVE_SYSTEM
                            or SceneActionIDs.RESET_COMPONENT
                            or SceneActionIDs.RESET_SYSTEM
                            or SceneActionIDs.SET_SCENE_INDEX
                            or SceneActionIDs.SET_COMPONENT_INDEX
                            or SceneActionIDs.SET_SYSTEM_INDEX
                            or "editor/undo"
                            or "editor/redo"
                            or SceneActionIDs.SAVE
                            or SceneActionIDs.SAVE_SCENE_TO_DIRECTORY
                            or SceneActionIDs.SAVE_PREFAB_ASSET
                            or SceneActionIDs.OVERWRITE_PREFAB_ASSET
                            or SceneActionIDs.SET_PROPERTY
                            or SceneActionIDs.SET_PROPERTIES)
        ) {
            throw new InvalidDataException("Unknown Scene action.");
        }
        EditorActionRequest request = call.argument is null
                                      ? new EditorActionRequest(call.id, targets)
                                      : new EditorActionRequest(
                                          call.id,
                                          m_interactions.Describe(call.id).Single().argumentContract,
                                          call.argument,
                                          targets
                                      );
        if (call.gesture == Guid.Empty)
        {
            return ReceiptAsync(m_interactions.Execute(request));
        }
        if (call.id != SceneActionIDs.SET_PROPERTY || m_clientGesture is not null && m_gestureID != call.gesture)
        {
            throw new InvalidOperationException("Conflicting Scene gesture.");
        }
        m_clientGesture ??= new EditorEditGesture(m_interactions, "Change Property");
        m_gestureID = call.gesture;
        EditorActionResult preview = m_clientGesture.Execute(request);
        if (!preview.accepted) ReleaseGesture();
        return ReceiptAsync(preview);
    }

    private static async Task<byte[]> ReceiptAsync(EditorActionResult result)
    {
        if (result.completion is { } completion) result = await completion.ConfigureAwait(false);
        return JsonSerializer.SerializeToUtf8Bytes(
            new SceneEditReceipt(result.status, result.message, result.objects.Select(SceneTarget.Capture).ToArray())
        );
    }

    private static async Task<byte[]> CaptureAsync(EditorQueryResult result)
    {
        if (result.completion is { } completion) result = await completion.ConfigureAwait(false);
        if (!result.succeeded) throw new InvalidOperationException(result.message);
        return result.value switch
        {
            IReadOnlyList<SceneObjectSnapshot> nodes => JsonSerializer.SerializeToUtf8Bytes(nodes.Select(CaptureNode)),
            IReadOnlyList<ScenePropertySnapshot> fields => JsonSerializer.SerializeToUtf8Bytes(fields.Select(CaptureField)),
            IReadOnlyList<SceneAssetSnapshot> assets => JsonSerializer.SerializeToUtf8Bytes(assets.Select(CaptureAsset)),
            IReadOnlyList<SceneTypeSnapshot> types => JsonSerializer.SerializeToUtf8Bytes(types),
            _ => throw new InvalidDataException("Unknown Scene query result.")
        };
    }

    private static SceneNode CaptureNode(SceneObjectSnapshot item)
        => new(
            SceneTarget.Capture(item.reference),
            SceneTarget.Capture(item.scene),
            item.parent is { } parent ? SceneTarget.Capture(parent) : null,
            item.kind,
            item.typeID,
            item.typeName,
            item.name,
            item.isEditable,
            item.isDirty,
            item.isMissing,
            item.isEnabled,
            item.tag,
            item.layerIndex,
            item.siblingIndex ?? item.collectionIndex,
            item.hierarchyRevision
        );

    private static SceneField CaptureField(ScenePropertySnapshot field)
        => new(
            SceneTarget.Capture(field.target),
            field.inspection.name,
            field.inspection.label,
            field.canWrite,
            field.isProjected,
            field.json is null ? field.unavailableReason : field.readOnlyReason,
            field.contracts.FirstOrDefault()?.contract ?? string.Empty,
            field.json
        );

    private static SceneAssetEntry CaptureAsset(SceneAssetSnapshot asset)
        => new(
            asset.path,
            asset.persistentID,
            asset.typeID,
            asset.typeName,
            asset.openTarget is { } scene ? SceneTarget.Capture(scene) : null,
            asset.prefabTarget is { } prefab ? SceneTarget.Capture(prefab) : null
        );
}
