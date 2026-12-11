using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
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
        Control input = AvaloniaInspector.CreateDataText(
            "Value",
            value,
            text,
            candidate => setValue(property.encode(candidate?.ToJsonString() ?? "null"))
        );
        return Field("Value", input);
    }

    private static Control? ExtensionSegmentFields(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationExtensionTrack? track,
        AnimationTrackEditor editor,
        Guid selectedKey,
        bool canEdit,
        InspectionEdits edits
    ) {
        if (track is null || editor.transitionModes.Count == 0)
        {
            return null;
        }
        int index = Array.FindIndex(track.keys, key => key.id == selectedKey);
        if (index < 0 || index + 1 >= track.keys.Length)
        {
            return null;
        }
        AnimationExtensionKey key = track.keys[index];
        var segment = new AnimationSegmentEditor(editor.transitionModes.Select(mode => new Choice<string?>(mode.Key, mode.Value)))
        {
            IsEnabled = canEdit
        };
        segment.Load(key.outgoingTransitionID, key.outgoingCurve);
        edits.fields.Add(edit =>
        {
            if (segment.transition == key.outgoingTransitionID && segment.curve == key.outgoingCurve)
            {
                return;
            }
            AnimationMotion changed = Copy((edit.motions ?? asset.motions).First(item => item.id == motion.id));
            AnimationExtensionKey[] keys = track.keys.ToArray();
            keys[index] = new AnimationExtensionKey
            {
                id = key.id,
                frame = key.frame,
                value = key.value,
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
        private readonly AnimationCurveEditor m_curve = new() { Height = 140, IsVisible = false };

        internal AnimationSegmentEditor(IEnumerable<Choice<string?>> supported)
        {
            Classes.Add("inspector-fields");
            m_picker = Picker([new Choice<string?>(null, "Step"), ..supported], (string?)null);
            AutomationProperties.SetName(m_curve, "Transition curve");
            ToolTip.SetTip(m_curve, "Horizontal is segment time. Vertical is transition progress.");
            m_picker.SelectionChanged += (
                _,
                _
            ) => m_curve.IsVisible = transition is not null;
            Children.Add(Field("To Next Key", m_picker));
            Children.Add(m_curve);
        }

        internal string? transition => (m_picker.SelectedItem as Choice<string?>)?.id;

        internal AnimationBezierCurve? curve => transition is null ? null : m_curve.curve;

        internal void Load(
            string? transitionID,
            AnimationBezierCurve? value
        ) {
            m_curve.curve = value ?? AnimationBezierCurve.linear;
            Choice<string?>[] choices = m_picker.Items.Cast<Choice<string?>>().ToArray();
            m_picker.SelectedItem = choices.FirstOrDefault(choice => choice.id == transitionID) ?? choices[0];
        }
    }
}
