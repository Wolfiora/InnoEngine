using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Animation;

[EditorQuery("animation/bindings", description = "Lists binding protocols used by an open Animation draft and available track editors.")]
internal sealed class AnimationBindingsQuery(
    AnimationDocuments documents
) : EditorQuery<Guid, IReadOnlyList<AnimationBindingsQuery.Binding>>
{
    /// <inheritdoc/>
    protected override IReadOnlyList<Binding> Capture(EditorQueryContext<Guid> context)
    {
        if (!documents.IsOpen(context.argument))
        {
            throw new ArgumentException("Open the Animation document before querying its bindings.");
        }
        var bindings = new HashSet<(string id, AnimationValueKind? kind)>();
        foreach (AnimationMotion motion in documents.Read(context.argument).motions)
        {
            foreach (AnimationTrack track in motion.tracks)
            {
                if (track.keyframes.Length > 0)
                {
                    bindings.Add((track.bindingId, track.keyframes[0].value.kind));
                }
            }
            foreach (AnimationExtensionTrack track in motion.extensionTracks)
            {
                bindings.Add((track.bindingId, null));
            }
        }
        Dictionary<string, string> editors = documents.trackEditors.ToDictionary(
            static editor => editor.bindingID,
            static editor => editor.label
        );
        HashSet<string> used = bindings.Select(static binding => binding.id).ToHashSet(StringComparer.Ordinal);
        foreach (string id in editors.Keys)
        {
            if (!used.Contains(id))
            {
                bindings.Add((id, null));
            }
        }
        return bindings
            .OrderBy(static binding => binding.id, StringComparer.Ordinal)
            .ThenBy(static binding => binding.kind)
            .Skip(context.offset)
            .Take(context.count)
            .Select(binding => new Binding(
                binding.id,
                binding.kind,
                editors.GetValueOrDefault(binding.id),
                used.Contains(binding.id),
                documents.CanBind(binding.id, binding.kind)
            ))
            .ToArray();
    }

    internal readonly record struct Binding(
        string id,
        AnimationValueKind? numericKind,
        string? editorLabel,
        bool usedByDraft,
        bool hasRuntimeBinding
    );
}
