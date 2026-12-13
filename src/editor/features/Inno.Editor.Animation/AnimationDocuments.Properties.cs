using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Core.Serialization;
using Inno.Editor.Core;
using Inno.Editor.Inspection;
using Inno.Editor.Interactions;
using Inno.Editor.Scene;
using Inno.Extensibility.Types;
using Inno.Runtime;
using Inno.Scene;
using Inno.Scripting.Api;

namespace Inno.Editor.Animation;

public sealed partial class AnimationDocuments
{
    /// <summary>
    /// Lists writable animated properties supplied by the selected scene object.
    /// </summary>
    /// <param name="context">
    /// The editor session supplying selection and scene ownership.
    /// </param>
    /// <returns>
    /// Track editors ready to participate in Add Track.
    /// </returns>
    [ScriptingApiIgnore]
    public IEnumerable<AnimationTrackEditor> GetSelectedPropertyTracks(EditorContext context)
    {
        if (GetSelectedObject(context) is not { } owner
            || !context.modules.TryGet(out IEditorSceneWorkspace? workspace)
            || !workspace.CanEdit(owner.scene)
        ) {
            yield break;
        }
        foreach (GameComponent component in owner.GetComponents().DistinctBy(component => component.GetType()))
        {
            Type type = component.GetType();
            if (!m_types.TryGetTypeRef(type, out TypeRef reference))
            {
                continue;
            }
            foreach (SerializationMemberMetadata member in m_serialization.GetMetadata(type).members)
            {
                if (!AnimationPropertyBinding.IsEligible(member))
                {
                    continue;
                }
                InspectionPropertyState inspection = m_inspectionMetadata.Describe(component, member.name);
                if (inspection.isReadOnly
                    || !SceneQueries.IsInspectorPropertyRowVisible(SceneObjectKind.Component, component is GameBehavior, inspection)
                ) {
                    continue;
                }
                var binding = new AnimationPropertyBinding(reference.stableID, member.name);
                yield return new PropertyTrackEditor(this, context, binding, type, member, null);
                foreach ((string key, AnimationPropertyChannel channel) in AnimationPropertyBinding.GetChannels(m_types, type, member))
                {
                    yield return new PropertyTrackEditor(this, context, binding with { channel = key }, type, member, channel);
                }
            }
        }
    }

    /// <summary>
    /// Resolves a registered or metadata-driven animation track editor.
    /// </summary>
    /// <param name="context">
    /// The editor session supplying selection and scene ownership.
    /// </param>
    /// <param name="id">
    /// The authored track binding.
    /// </param>
    /// <returns>
    /// The current editor, or null if the binding is unavailable.
    /// </returns>
    [ScriptingApiIgnore]
    public AnimationTrackEditor? FindTrackEditor(
        EditorContext context,
        string id
    ) {
        if (m_trackEditors.TryGetValue(id, out AnimationTrackEditor? editor))
        {
            return editor;
        }
        return AnimationPropertyBinding.TryParse(id, out AnimationPropertyBinding binding)
               && binding.Resolve(m_types, m_serialization) is { } resolution
               ? new PropertyTrackEditor(this, context, binding, resolution.component, resolution.member, resolution.channel)
               : null;
    }

    /// <summary>
    /// Describes the detached key field for a metadata-driven track when it has a scalar editor contract.
    /// </summary>
    /// <param name="editor">
    /// The resolved track editor.
    /// </param>
    /// <param name="key">
    /// A stored key or a staged value. If absent, the field starts from the selected object's value.
    /// </param>
    /// <returns>
    /// The field kind, initial JSON and encoder, or null when the track uses a capture or custom picker.
    /// </returns>
    [ScriptingApiIgnore]
    public (EditorActionValueKind kind, string json, Func<string, AnimationExtensionValue> encode)? DescribePropertyKey(
        AnimationTrackEditor editor,
        AnimationExtensionValue? key
    ) => editor is PropertyTrackEditor property ? property.DescribeKey(key) : null;

    internal bool CanBind(
        string bindingID,
        AnimationValueKind? kind
    ) {
        TypeCacheSnapshot types = m_types.current;
        foreach (TypeRef reference in types.GetTypesWithAttribute<AnimationBindingProviderAttribute>())
        {
            AnimationBindingProviderAttribute declaration = types.GetAttribute<AnimationBindingProviderAttribute>(reference, false)!;
            if (string.Equals(declaration.bindingID.value, bindingID, StringComparison.Ordinal)
                && (declaration.isExtension ? kind is null : declaration.kind == kind)
            ) {
                return true;
            }
        }
        if (!AnimationPropertyBinding.TryParse(bindingID, out AnimationPropertyBinding binding)
            || binding.Resolve(m_types, m_serialization) is not { } property
        ) {
            return false;
        }

        Type type = property.channel?.valueType ?? property.member.type;
        return kind is null || AnimationPropertyBinding.GetNumericKind(type) == kind;
    }

    private static GameObject? GetSelectedObject(EditorContext context)
    {
        if (!context.modules.TryGet(out IEditorSceneWorkspace? workspace) || !workspace.canPersist)
        {
            return null;
        }
        List<object> targets = [];
        context.queries.GetSelection().CopyTargets(context, targets);
        GameObject? owner = targets.LastOrDefault() switch
        {
            GameObject { isRuntimeValid: true } item => item,
            GameComponent { isDestroyed: false } component => component.gameObject,
            _ => null
        };
        return owner is not null && workspace.scenes.Contains(owner.scene) ? owner : null;
    }

    private static string GetTypePath(Type type)
        => type.DeclaringType is { } declaring ? $"{GetTypePath(declaring)}/{type.Name}" : type.Name;

    private static string GetTrackLabel(
        Type componentType,
        AnimationPropertyBinding binding
    ) {
        string path = $"{GetTypePath(componentType)}/{binding.member}";
        return binding.channel is { } channel ? $"{path}/{channel}" : path;
    }

    private sealed class PropertyTrackEditor(
        AnimationDocuments documents,
        EditorContext context,
        AnimationPropertyBinding binding,
        Type componentType,
        SerializationMemberMetadata member,
        AnimationPropertyChannel? channel
    ) : AnimationTrackEditor
    {
        /// <inheritdoc/>
        public override string bindingID => binding.id;

        /// <inheritdoc/>
        public override string label { get; } = GetTrackLabel(componentType, binding);

        /// <inheritdoc/>
        public override IReadOnlyList<string> conflictingBindings
            => channel is null ? [] : [(binding with { channel = null }).id];

        /// <inheritdoc/>
        public override IReadOnlyDictionary<string, string> transitionModes
            => AnimationPropertyBinding.GetTransitionModes(documents.m_types, valueType);

        /// <inheritdoc/>
        public override AnimationExtensionValue? CreateExtensionKey(AnimationExtensionValue? staged)
        {
            if (staged is not null)
            {
                return staged;
            }
            GameComponent? target = FindCaptureTarget();
            if (target is null)
            {
                throw new InvalidOperationException($"Select a scene object with {componentType.Name} to record {member.name}.");
            }
            return Capture(ReadTargetValue(target));
        }

        /// <inheritdoc/>
        public override void BuildKeyPicker(
            EditorPanelContent content,
            Action<AnimationExtensionValue?> setValue
        ) {
            if (FindCaptureTarget() is null)
            {
                content.AddLabel($"Select a scene object with {componentType.Name} to capture {member.name}.");
                return;
            }
            content.AddButton("Capture Selected Value", () => setValue(CreateExtensionKey(null)));
        }

        internal (EditorActionValueKind, string, Func<string, AnimationExtensionValue>)? DescribeKey(AnimationExtensionValue? key)
        {
            EditorActionValueKind kind = documents.m_editorValueCodec.Describe(valueType, documents.m_serialization)[0].kind;
            if (kind is not (EditorActionValueKind.Boolean or EditorActionValueKind.Integer or EditorActionValueKind.Number
                             or EditorActionValueKind.Text or EditorActionValueKind.Guid)
            ) {
                return null;
            }
            GameComponent? target = key is null ? FindCaptureTarget() : null;
            if (key is null && target is null)
            {
                return null;
            }
            object? value = key is null
                            ? ReadTargetValue(target!)
                            : AnimationPropertyBinding.Restore(documents.m_serialization, documents.m_assets, valueType, key);
            return (kind, documents.m_editorValueCodec.WriteJson(value, valueType, documents.m_serialization),
                json => Capture(documents.m_editorValueCodec.ReadJson(json, valueType, documents.m_serialization)));
        }

        private Type valueType => channel?.valueType ?? member.type;

        private GameComponent? FindCaptureTarget()
            => GetSelectedObject(context)?.GetComponents()
                .FirstOrDefault(component => component.GetType() == componentType);

        private object? ReadTargetValue(GameComponent target) => channel is null ? member.GetValue(target) : channel.read(target, member);

        private AnimationExtensionValue Capture(object? value)
            => binding.Capture(documents.m_serialization, documents.m_assets, valueType, value);
    }
}
