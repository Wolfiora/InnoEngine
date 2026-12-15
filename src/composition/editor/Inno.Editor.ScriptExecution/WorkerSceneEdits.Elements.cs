using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Inno.Extensibility.Types;
using Inno.Scene;
using Inno.Scene.Components;
using Inno.Scripting.Execution;

namespace Inno.Editor.ScriptExecution;

internal sealed partial class WorkerSceneEdits
{
    private readonly SceneElementSerialization m_elements = new();

    private ScriptExecutionSceneEditReceipt EditElement(ScriptExecutionSceneEdit edit)
    {
        ScriptExecutionSceneElementEdit element = edit.element!;
        bool component = element.kind == ScriptExecutionSceneElementKind.Component;
        ScriptExecutionSceneTarget address = edit.targets[0];
        GameObject? gameObject = component ? Resolve<GameObject>(address) : null;
        GameScene? scene = component ? gameObject?.scene : Resolve<GameScene>(address);
        ScriptExecutionSceneRevision expectedScene = edit.revisions[0];
        if (scene is null || Resolve<GameScene>(expectedScene.scene) is not { } capturedScene)
        {
            return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
        }
        if (!ReferenceEquals(scene, capturedScene) || scene.hierarchyRevision != expectedScene.revision
            || scene.elementRevision != expectedScene.elementRevision
        ) {
            return Reply(ScriptExecutionSceneEditState.Conflict);
        }
        if (element.replay is { } replay && !CryptographicOperations.FixedTimeEquals(
            ProveElement(expectedScene.scene, address, element, replay.persistentID, replay.content),
            Base64Url.DecodeFromChars(replay.proof)
        )) {
            return Reply(ScriptExecutionSceneEditState.Rejected);
        }

        EngineObject[] before = Members().ToArray();
        if (edit.operation == ScriptExecutionSceneEditOperation.RemoveElement)
        {
            ScriptExecutionSceneTarget target = edit.targets[1];
            EngineObject? entry = component ? Resolve<GameComponent>(target) : Resolve<GameSystem>(target);
            if (entry is null)
            {
                return Reply(ScriptExecutionSceneEditState.TargetUnavailable);
            }
            if (entry is Transform or MissingGameComponent or MissingGameSystem)
            {
                return Reply(ScriptExecutionSceneEditState.Rejected);
            }
            if (element.index >= before.Length || !ReferenceEquals(before[element.index], entry)
                || types.GetTypeRef(entry.GetType()).stableID != element.typeID
            ) {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
            ulong revision = scene.presentationRevision;
            string content;
            try
            {
                bool canRemove = m_elements.CanRemoveElement(entry, serialization, owner.assets);
                if (scene.presentationRevision != revision)
                {
                    return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
                }
                if (!canRemove)
                {
                    return Reply(ScriptExecutionSceneEditState.Conflict);
                }
                content = Capture(entry);
            }
            catch (Exception)
            {
                return Reply(
                    scene.presentationRevision == revision
                    ? ScriptExecutionSceneEditState.Fault
                    : ScriptExecutionSceneEditState.OutcomeUnknown
                );
            }
            if (scene.presentationRevision != revision)
            {
                return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
            }
            if (content.Length > ScriptExecutionSceneElementReplay.CONTENT_LIMIT)
            {
                return Reply(ScriptExecutionSceneEditState.Rejected);
            }
            if (element.replay is { } expected && expected.content != content)
            {
                return Reply(ScriptExecutionSceneEditState.Conflict);
            }
            try
            {
                return Remove(entry) && Members().SequenceEqual(
                    before.Where((
                        _,
                        index
                    ) => index != element.index)
                )
                       && owner.scenes.FindCommitted<EngineObject>(target.persistentID) is null
                       ? Changed(target, content, existsAfter: false)
                       : Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
            }
            catch (Exception)
            {
                return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);
            }
        }

        bool restore = edit.operation == ScriptExecutionSceneEditOperation.RestoreElement;
        if (element.index > before.Length || !restore && element.index != before.Length
            || element.replay is { } captured && owner.scenes.FindCommitted<EngineObject>(captured.persistentID) is not null
        ) {
            return Reply(ScriptExecutionSceneEditState.Conflict);
        }
        var declaration = new TypeRef(element.typeID);
        Type baseType = component ? typeof(GameComponent) : typeof(GameSystem);
        if (!types.TryResolve(declaration, out Type? type) || type is not { IsAbstract: false, ContainsGenericParameters: false }
            || !type.IsSubclassOf(baseType) || type == typeof(Transform)
            || type == typeof(MissingGameComponent) || type == typeof(MissingGameSystem)
        ) {
            return Reply(ScriptExecutionSceneEditState.Rejected);
        }
        Type multiplicity = component ? typeof(AllowMultipleComponentAttribute) : typeof(AllowMultipleSystemAttribute);
        if (before.Any(member => member.GetType() == type) && !type.IsDefined(multiplicity, inherit: component))
        {
            return Reply(ScriptExecutionSceneEditState.Conflict);
        }
        EngineObject? created = null;
        try
        {
            if (element.replay is { } state)
            {
                byte[] data = Base64Url.DecodeFromChars(state.content);
                created = component
                          ? m_elements.RestoreComponent(
                              gameObject!,
                              declaration,
                              state.persistentID,
                              element.index,
                              data,
                              serialization,
                              owner.assets
                          )
                          : m_elements.RestoreSystem(
                              scene,
                              declaration,
                              state.persistentID,
                              element.index,
                              data,
                              serialization,
                              owner.assets
                          );
            }
            else
            {
                created = component ? gameObject!.AddComponent(type) : scene.AddSystem(type);
            }
            ulong revision = scene.presentationRevision;
            string content = Capture(created);
            EngineObject[] after = Members().ToArray();
            if (scene.presentationRevision == revision && content.Length <= ScriptExecutionSceneElementReplay.CONTENT_LIMIT
                && (element.replay is null || element.replay.content == content)
                && after.Length == before.Length + 1 && ReferenceEquals(after[element.index], created)
                && after.Where((
                    _,
                    index
                ) => index != element.index).SequenceEqual(before)
            ) {
                return Changed(CaptureTarget(created), content, existsAfter: true);
            }
        }
        catch (Exception)
        {
            // Constructors and lifecycle callbacks can affect objects outside the edited collection.
        }
        if (created is { isDestroyed: false })
        {
            try
            {
                _ = Remove(created);
            }
            catch (Exception)
            {
                // The worker cannot confirm exact rollback, even if the new member detached.
            }
        }
        return Reply(ScriptExecutionSceneEditState.OutcomeUnknown);

        IReadOnlyList<EngineObject> Members() => component ? gameObject!.GetComponents() : scene.GetSystems();

        bool Remove(EngineObject target)
            => component ? gameObject!.RemoveComponent((GameComponent)target) : scene.RemoveSystem((GameSystem)target);

        string Capture(EngineObject target)
            => Base64Url.EncodeToString(m_elements.CaptureState(target, serialization, owner.assets));

        ScriptExecutionSceneEditReceipt Changed(
            ScriptExecutionSceneTarget target,
            string content,
            bool existsAfter
        ) {
            Guid id = target.persistentID;
            string proof = Base64Url.EncodeToString(ProveElement(expectedScene.scene, address, element, id, content));
            return new(
                edit.requestID,
                ScriptExecutionSceneEditState.Applied,
                [],
                elementChange: new ScriptExecutionSceneElementChange(
                    expectedScene.scene,
                    address,
                    target,
                    element with { replay = new ScriptExecutionSceneElementReplay(id, content, proof) },
                    existsAfter
                )
            );
        }

        ScriptExecutionSceneEditReceipt Reply(ScriptExecutionSceneEditState state) => new(edit.requestID, state, []);
    }

    private byte[] ProveElement(
        ScriptExecutionSceneTarget scene,
        ScriptExecutionSceneTarget address,
        ScriptExecutionSceneElementEdit element,
        Guid persistentID,
        string content
    ) => HMACSHA256.HashData(
        m_structureProofKey,
        Encoding.UTF8.GetBytes(
            FormattableString.Invariant(
                $"element:{scene.persistentID:N}:{address.persistentID:N}:{(int)element.kind}:{element.typeID:N}:{persistentID:N}:{element.index};{content}"
            )
        )
    );
}
