using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Inno.Animation;
using Inno.Editor.Animation;
using Inno.Editor.Interactions;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private Control ExtensionKeyPicker(
        AnimationTrackEditor editor,
        AnimationExtensionValue? key,
        Action<AnimationExtensionValue?> setValue,
        bool pinned = false
    ) {
        if (m_documents?.DescribePropertyKey(editor, key) is not { } property)
        {
            return HostTrackContent(content => editor.BuildKeyPicker(content, setValue), pinned);
        }
        JsonNode? value = JsonNode.Parse(property.json);
        if (property.kind == EditorActionValueKind.Boolean)
        {
            var toggle = new CheckBox { IsChecked = value?.GetValue<bool>() == true };
            AutomationProperties.SetName(toggle, "Value");
            toggle.IsCheckedChanged += (
                _,
                _
            ) => setValue(property.encode(toggle.IsChecked == true ? "true" : "false"));
            return Field("Value", toggle);
        }
        bool text = property.kind is EditorActionValueKind.Text or EditorActionValueKind.Guid;
        Control input = m_inspectorControls.CreateDataText(
            "Value",
            value,
            text,
            candidate => setValue(property.encode(candidate?.ToJsonString() ?? "null"))
        );
        return Field("Value", input);
    }

    private Control SelectedExtensionKeyFields(
        AnimationAsset asset,
        AnimationMotion motion,
        string binding,
        AnimationTrackEditor editor,
        AnimationExtensionKey selected,
        bool canEdit,
        InspectionEdits edits,
        bool pinned = false
    ) {
        AnimationExtensionValue? staged = selected.value;
        Control picker = ExtensionKeyPicker(editor, staged, value => staged = value, pinned);
        picker.IsEnabled = canEdit;
        if (canEdit)
        {
            edits.fields.Add(edit =>
            {
                if (ReferenceEquals(staged, selected.value))
                {
                    return;
                }
                AnimationMotion changed = Copy((edit.motions ?? asset.motions).First(item => item.id == motion.id));
                int index = Array.FindIndex(changed.extensionTracks, track => track.bindingId == binding);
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
        return picker;
    }

    private Control? ExtensionSegmentFields(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationExtensionTrack? track,
        AnimationTrackEditor editor,
        Guid selectedKey,
        bool canEdit,
        InspectionEdits edits
    ) {
        if (track is null)
        {
            return null;
        }
        int index = Array.FindIndex(track.keys, key => key.id == selectedKey);
        if (index < 0 || index + 1 >= track.keys.Length)
        {
            return null;
        }
        AnimationExtensionKey key = track.keys[index];
        IReadOnlyDictionary<string, string> modes = editor.transitionModes;
        var segment = new AnimationSegmentEditor(this, modes.Select(mode => new Choice<string?>(mode.Key, mode.Value)))
        {
            IsEnabled = canEdit && modes.Count > 0
        };
        if (modes.Count == 0)
        {
            return segment;
        }
        segment.Load(key.outgoingTransitionID, key.outgoingCurve);
        edits.fields.Add(edit =>
        {
            if (segment.transition == key.outgoingTransitionID && segment.curve == key.outgoingCurve)
            {
                return;
            }
            AnimationMotion changed = Copy((edit.motions ?? asset.motions).First(item => item.id == motion.id));
            int trackIndex = Array.FindIndex(changed.extensionTracks, item => item.bindingId == track.bindingId);
            AnimationExtensionKey[] keys = changed.extensionTracks[trackIndex].keys.ToArray();
            AnimationExtensionKey updated = keys[index];
            keys[index] = new AnimationExtensionKey
            {
                id = updated.id,
                frame = updated.frame,
                value = updated.value,
                outgoingTransitionID = segment.transition,
                outgoingCurve = segment.curve
            };
            var replacement = new AnimationExtensionTrack { bindingId = track.bindingId, keys = keys };
            changed.extensionTracks = changed.extensionTracks
                .Select(item => item.bindingId == track.bindingId ? replacement : item)
                .ToArray();
            SetEditedMotion(edit, asset, changed);
        });
        return segment;
    }

    private sealed class AnimationSegmentEditor : StackPanel
    {
        private readonly ComboBox m_picker;
        private readonly AnimationCurveEditor m_curve = new() { Height = 140 };

        internal AnimationSegmentEditor(
            AnimationWorkspace workspace,
            IEnumerable<Choice<string?>> supported
        ) {
            Classes.Add("inspector-fields");
            m_picker = workspace.Picker([new Choice<string?>(null, "Step"), ..supported], (string?)null);
            var frame = new Border
            {
                Classes = { "document-inspector-frame" },
                Child = m_curve,
                Margin = new Thickness(0, 4, 0, 0),
                IsVisible = false
            };
            AutomationProperties.SetName(m_curve, "Transition curve");
            ToolTip.SetTip(m_curve, "Horizontal is segment time. Vertical is transition progress.");
            m_picker.SelectionChanged += (
                _,
                _
            ) => frame.IsVisible = transition is not null;
            Children.Add(workspace.Field("Transition", m_picker));
            Children.Add(frame);
        }

        internal string? transition => (m_picker.SelectedItem as Choice<string?>)?.id;

        internal AnimationBezierCurve? curve => transition is null ? null : m_curve.curve;

        internal void Load(
            string? transitionID,
            AnimationBezierCurve? value
        ) {
            m_curve.curve = value ?? new AnimationBezierCurve();
            Choice<string?>[] choices = m_picker.Items.Cast<Choice<string?>>().ToArray();
            m_picker.SelectedItem = choices.FirstOrDefault(choice => choice.id == transitionID) ?? choices[0];
        }
    }
}
