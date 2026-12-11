using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Editor.Animation;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private readonly List<TrackInspectorContent> m_pinnedTrackContent = [];
    private AnimationInspectionTarget? m_pinnedTarget;
    private AnimationInspection? m_pinnedInspection;
    private Guid m_pinnedRevision;
    private Action? m_advancePinnedPreview;
    private string? m_pinnedBlendChild;

    internal AnimationInspection? ResolvePinnedInspection(AnimationInspectionTarget target)
    {
        if (m_document is not { } document || document.documentID != target.document || m_asset is not { } asset
            || m_documents is not { } documents
        ) {
            ClearPinnedInspection();
            return null;
        }
        if (m_pinnedTarget == target && m_pinnedRevision == m_revision)
        {
            return m_pinnedInspection;
        }
        string? blendChild = m_pinnedTarget == target ? m_pinnedBlendChild : null;
        ClearPinnedInspection();
        m_pinnedTarget = target;
        m_pinnedBlendChild = blendChild;
        m_pinnedRevision = m_revision;
        bool canEdit = !documents.drafts.GetDraft(document.assetID).readOnly;
        m_pinnedInspection = target.mode switch
        {
            AnimationEditorMode.StateMachine => PinnedStateInspection(asset, target, canEdit),
            AnimationEditorMode.BlendTree => PinnedBlendInspection(asset, target, canEdit),
            _ => PinnedClipInspection(asset, target, canEdit)
        };
        return m_pinnedInspection;
    }

    internal void ClearPinnedInspection()
    {
        foreach (TrackInspectorContent content in m_pinnedTrackContent)
        {
            content.Dispose();
        }
        m_pinnedTrackContent.Clear();
        m_pinnedTarget = null;
        m_pinnedInspection = null;
        m_pinnedBlendChild = null;
        m_advancePinnedPreview = null;
    }

    private void RebindPinnedBlendChild(
        AnimationAsset? previous,
        AnimationAsset asset
    ) {
        if (m_pinnedTarget is { mode: AnimationEditorMode.BlendTree, track: not null } target
            && ChangedBlendChild(previous?.FindBlendTree(target.item), asset.FindBlendTree(target.item)) is { } changed
            && changed.before.value == (m_pinnedBlendChild ?? target.track)
        ) {
            m_pinnedBlendChild = changed.after.value;
        }
    }

    private AnimationInspection PinnedStateInspection(
        AnimationAsset asset,
        AnimationInspectionTarget target,
        bool canEdit
    ) {
        var edits = new InspectionEdits();
        Control? fields = StateSelectionFields(asset, target, edits);
        if (fields is not null)
        {
            fields.IsEnabled = canEdit;
        }
        var (transport, preview, status, _, advance) = StatePreview(asset, null, pinned: true);
        m_advancePinnedPreview = advance;
        return CreateInspection(canEdit ? edits : null, transport, preview, status, fields is null ? [] : [fields]);
    }

    private AnimationInspection? PinnedBlendInspection(
        AnimationAsset asset,
        AnimationInspectionTarget target,
        bool canEdit
    ) {
        if (asset.FindBlendTree(target.item) is not { } tree)
        {
            return null;
        }
        string? child = m_pinnedBlendChild ?? target.track;
        int index = Array.FindIndex(tree.children, item => BlendLeaf(item.threshold).value == child);
        var preview = new BlendTreePreview(asset, tree, 1f);
        m_advancePinnedPreview = preview.Advance;
        var edits = new InspectionEdits();
        return CreateInspection(
            canEdit ? edits : null,
            PlaybackToggle(() => preview.isPlaying, preview.Play, preview.Stop),
            BlendPreviewSurface(asset, tree, preview, pinned: true),
            null,
            index >= 0
            ? AvaloniaInspectorControls.CreateInspectorSection("Motion", BlendChildFields(asset, tree, index, canEdit, edits))
            : AvaloniaInspectorControls.CreateInspectorSection("Blend Tree", BlendTreeFields(asset, tree, canEdit, edits))
        );
    }

    private AnimationInspection? PinnedClipInspection(
        AnimationAsset asset,
        AnimationInspectionTarget target,
        bool canEdit
    ) {
        if (!asset.TryGetMotion(target.item, out AnimationMotion? motion))
        {
            return null;
        }
        int frame = Math.Clamp(target.frame, 0, motion.frameCount - 1);
        AnimationTrackEditor? editor = target.track is { } binding ? FindTrackEditor(binding) : null;
        AnimationExtensionTrack? extension = motion.extensionTracks.FirstOrDefault(track => track.bindingId == target.track);
        AnimationTrack? numeric = motion.tracks.FirstOrDefault(track => NUMERIC_PREFIX + track.bindingId == target.track);
        Control preview = editor is null
                          ? PreviewMessage("No visual track selected")
                          : ClipTrackPreview(editor, () => extension?.SampleSegment(frame) ?? default, pinned: true);
        Control? fields = null;
        var edits = new InspectionEdits();
        if (numeric is not null)
        {
            fields = AvaloniaInspectorControls.CreateInspectorSection(
                TrackLabel(numeric.bindingId),
                PinnedNumericProperties(asset, motion, numeric, target.edge, frame, canEdit, edits),
                menu: TrackCommands(asset, motion, numeric, null, canEdit)
            );
        }
        else if (editor is not null)
        {
            var details = new StackPanel { Classes = { "inspector-fields" } };
            if (ExtensionSegmentFields(asset, motion, extension, editor, target.edge, canEdit, edits) is { } segment)
            {
                details.Children.Add(segment);
            }
            if (canEdit && extension?.keys.Any(key => key.id == target.edge) == true)
            {
                AnimationExtensionKey selected = extension.keys.Single(key => key.id == target.edge);
                AnimationExtensionValue? staged = selected.value;
                details.Children.Insert(0, ExtensionKeyPicker(editor, staged, value => staged = value, pinned: true));
                edits.fields.Add(edit =>
                {
                    if (ReferenceEquals(staged, selected.value))
                    {
                        return;
                    }
                    AnimationMotion changed = Copy((edit.motions ?? asset.motions).First(item => item.id == motion.id));
                    int index = Array.FindIndex(changed.extensionTracks, track => track.bindingId == editor.bindingID);
                    AnimationExtensionTrack track = changed.extensionTracks[index];
                    AnimationExtensionKey[] keys = track.keys.Select(key => (
                        key.id != selected.id ? key : new AnimationExtensionKey
                        {
                            id = key.id,
                            frame = key.frame,
                            value = staged,
                            outgoingTransitionID = key.outgoingTransitionID,
                            outgoingCurve = key.outgoingCurve
                        }
                    )).ToArray();
                    changed.extensionTracks = changed.extensionTracks.ToArray();
                    changed.extensionTracks[index] = new AnimationExtensionTrack { bindingId = track.bindingId, keys = keys };
                    SetEditedMotion(edit, asset, changed);
                });
            }
            fields = AvaloniaInspectorControls.CreateInspectorSection(
                editor.label,
                details,
                menu: TrackCommands(asset, motion, null, extension, canEdit)
            );
        }
        Control settings = AvaloniaInspectorControls.CreateInspectorSection("Clip Settings", ClipProperties(asset, motion, canEdit, edits));
        return CreateInspection(canEdit ? edits : null, null, preview, null, fields is null ? [settings] : [fields, settings]);
    }

    private void SetInspection(
        AnimationInspectionTarget? target,
        AnimationInspection? content,
        bool publish
    ) {
        AnimationInspectionTarget? previous = inspectionTarget;
        // Selection stores plain objects weakly. Keep the same instance across refreshes.
        inspectionTarget = previous == target ? previous : target;
        inspectionContent = content;
        m_updateInspection(this, previous, publish);
    }

    private void PresentInspection(
        AnimationInspectionTarget target,
        InspectionEdits? edits,
        Control? previewTools,
        Control? preview,
        Control? previewOptions,
        params Control[] sections
    ) => SetInspection(target, CreateInspection(edits, previewTools, preview, previewOptions, sections), m_inspectOnRefresh);

    private AnimationInspection CreateInspection(
        InspectionEdits? edits,
        Control? previewTools,
        Control? preview,
        Control? previewOptions,
        params Control[] sections
    ) {
        var body = new StackPanel { Classes = { "document-inspector" } };
        if (previewTools is not null || preview is not null)
        {
            var previewSection = new StackPanel { Classes = { "document-inspector-section" } };
            if (preview is not null)
            {
                previewSection.Children.Add(new Border { Classes = { "document-inspector-preview" }, Child = preview });
            }
            if (previewOptions is not null)
            {
                previewSection.Children.Add(previewOptions);
            }
            body.Children.Add(AvaloniaInspectorControls.CreateInspectorSection("Preview", previewSection, headerAction: previewTools));
        }
        foreach (Control section in sections)
        {
            body.Children.Add(section);
        }
        Guid revision = m_revision;
        Guid document = m_document!.documentID;
        return new AnimationInspection(body, edits is null ? null : Apply);

        void Apply()
        {
            if (m_document?.documentID != document || m_revision != revision)
            {
                return;
            }
            var edit = new AnimationEdit();
            edits!.Stage(edit);
            if (edit.motions is not null || edit.states is not null || edit.transitions is not null
                || edit.parameters is not null || edit.blendTrees is not null
            ) {
                QueueEdit(edit, keepFieldsOnFailure: true);
            }
        }
    }

    private void InspectCurrentView()
    {
        if (inspectionTarget is { } target)
        {
            SetInspection(
                target.mode == AnimationEditorMode.Timeline ? target with { edge = m_selectedKey, frame = m_playhead } : target,
                inspectionContent,
                true
            );
        }
    }

    private static Control PreviewMessage(string text)
        => new Border
    {
        MinHeight = 136,
        Padding = new Thickness(12),
        Child = new TextBlock
        {
            Text = text,
            Classes = { "secondary" },
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        }
    };

    internal sealed record AnimationInspection(
        Control content,
        Action? apply
    );

    private sealed class InspectionEdits
    {
        internal readonly List<Action<AnimationEdit>> fields = [];
        internal InspectionEdits? selection;

        internal void Stage(AnimationEdit edit)
        {
            foreach (Action<AnimationEdit> stage in fields)
            {
                stage(edit);
            }
            selection?.Stage(edit);
        }
    }
}
