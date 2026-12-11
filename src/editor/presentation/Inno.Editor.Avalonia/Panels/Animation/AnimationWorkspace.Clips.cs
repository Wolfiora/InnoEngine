using System;
using System.Diagnostics;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Inno.Animation;
using Inno.Editor.Animation;
using Inno.Editor.Core;
using Inno.Editor.Interactions;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private const string NUMERIC_PREFIX = "numeric/";
    private EditorPanelContent? m_trackControls;
    private ContentControl? m_trackHost;
    private AvaloniaTimeline? m_timeline;
    private TextBlock? m_frameLabel;
    private Button? m_clipPlayButton;
    private AnimationExtensionValue? m_newKey;
    private AnimationMotion? m_playbackMotion;
    private Guid m_clipID;
    private Guid m_selectedKey;
    private int m_playhead;
    private string m_binding = string.Empty;
    private bool m_playing;
    private double m_playTime;
    private long m_playTimestamp;

    private Control Clips(
        AnimationAsset asset,
        bool canEdit
    ) {
        AnimationMotion? motion = asset.motions.FirstOrDefault(item => item.id == m_clipID) ?? asset.motions.FirstOrDefault();
        m_clipID = motion?.id ?? Guid.Empty;
        ComboBox clips = Picker(asset.motions.Select(item => new Choice<Guid>(item.id, item.name)), m_clipID);
        clips.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (clips.SelectedItem is Choice<Guid> choice)
            {
                m_clipID = choice.id;
                m_playhead = 0;
                m_selectedKey = Guid.Empty;
                m_playing = false;
                m_refresh = true;
            }
        };
        Button newClip = Button("New Clip", () =>
        {
            var added = new AnimationMotion();
            m_clipID = added.id;
            m_playhead = 0;
            m_selectedKey = Guid.Empty;
            m_playing = false;
            QueueEdit(new AnimationEdit { motions = [..asset.motions, added] });
        });
        newClip.IsEnabled = canEdit;
        if (motion is null)
        {
            return new Border { Padding = INSET, Child = Row(clips, newClip) };
        }

        AnimationTrackEditor[] editors = m_documents?.trackEditors.ToArray() ?? [];
        Choice<string>[] bindings =
        [
            ..editors.Select(static editor => new Choice<string>(editor.bindingID, editor.label)),
            ..motion.extensionTracks.Where(track => !editors.Any(editor => editor.bindingID == track.bindingId))
                .Select(static track => new Choice<string>(track.bindingId, track.bindingId)),
            ..motion.tracks.Select(static track => new Choice<string>(NUMERIC_PREFIX + track.bindingId, track.bindingId))
        ];
        if (!bindings.Any(item => item.id == m_binding))
        {
            m_binding = bindings.FirstOrDefault()?.id ?? string.Empty;
            m_newKey = null;
        }
        string binding = m_binding;
        ComboBox tracks = Picker(bindings, binding);
        tracks.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (tracks.SelectedItem is Choice<string> choice)
            {
                m_binding = choice.id;
                m_selectedKey = Guid.Empty;
                m_newKey = null;
                m_refresh = true;
            }
        };

        m_playhead = Math.Clamp(m_playhead, 0, motion.frameCount - 1);
        m_playbackMotion = motion;
        m_frameLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        Button play = Button(m_playing ? "Pause" : "Play", () =>
        {
            m_playing = !m_playing;
            m_playTimestamp = Stopwatch.GetTimestamp();
            m_playTime = (double)m_playhead / motion.sampleRate;
        });
        Button remove = Button("Delete Clip", () =>
        {
            AnimationState[] states = asset.states.ToArray();
            for (int i = 0; i < states.Length; i++)
            {
                if (states[i].motionID == motion.id)
                {
                    states[i].motionID = Guid.Empty;
                }
            }
            AnimationBlendTree[] trees = asset.blendTrees.Select(tree => new AnimationBlendTree
            {
                id = tree.id,
                name = tree.name,
                parameterID = tree.parameterID,
                children = tree.children.Where(child => child.motionID != motion.id).ToArray()
            }).ToArray();
            QueueEdit(new AnimationEdit
            {
                motions = asset.motions.Where(item => item.id != motion.id).ToArray(),
                states = states,
                blendTrees = trees
            });
        });
        remove.IsEnabled = canEdit;
        WrapPanel tools = Row(clips, tracks, play, m_frameLabel, Menu("Clips", newClip, remove));
        tools.Margin = INSET;
        SetDock(tools, DockEdge.Top);

        Control properties = ClipProperties(asset, motion, canEdit);
        AnimationTrackEditor? trackEditor = editors.FirstOrDefault(editor => editor.bindingID == binding);
        AnimationExtensionTrack? extensionTrack = motion.extensionTracks.FirstOrDefault(track => track.bindingId == binding);
        AnimationTrack? numberTrack = motion.tracks.FirstOrDefault(track => NUMERIC_PREFIX + track.bindingId == binding);
        EditorTimelineKey[] keys = BuildTimelineKeys(motion, extensionTrack, numberTrack);

        var timeline = new AvaloniaTimeline(motion.frameCount, keys);
        m_timeline = timeline;
        if (!keys.Any(key => key.id == m_selectedKey))
        {
            m_selectedKey = Guid.Empty;
        }
        timeline.SetCursor(m_playhead, m_selectedKey);
        timeline.scrubbed += frame =>
        {
            m_playing = false;
            m_playhead = frame;
        };
        timeline.selected += key => m_selectedKey = key;

        Control? trackProperties = null;
        if (binding.Length > 0 && numberTrack is null)
        {
            trackProperties = ExtensionProperties(asset, motion, extensionTrack, trackEditor, timeline, binding, canEdit);
        }
        else if (numberTrack is not null)
        {
            trackProperties = NumericProperties(asset, motion, numberTrack, timeline, keys, canEdit);
        }
        play.SetValue(AutomationProperties.NameProperty, "Play or pause preview");
        m_clipPlayButton = play;
        UpdateClipCursor();

        var upper = new DockPanel { Children = { tools, timeline.GetView<Control>() } };
        StackPanel lower = Column(AvaloniaInspectorControls.CreateSection("Clip", properties));
        if (trackProperties is not null)
        {
            lower.Children.Add(AvaloniaInspectorControls.CreateSection("Track", trackProperties));
        }
        return Split(upper, lower);
    }

    private Control ClipProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        bool canEdit
    ) {
        var name = new TextBox { Text = motion.name };
        var frames = new NumericUpDown
        {
            Minimum = 1,
            Maximum = int.MaxValue,
            Increment = 1,
            FormatString = "0",
            Value = motion.frameCount
        };
        var rate = new NumericUpDown { Minimum = 1, Maximum = int.MaxValue, Increment = 1, FormatString = "0", Value = motion.sampleRate };
        var loop = new CheckBox { IsChecked = motion.loop };
        var binding = new TextBox { PlaceholderText = "Binding ID" };
        Control controls = Column(
            Field("Name", name),
            Field("Frames", frames),
            Field("Frames per second", rate),
            Field("Loop", loop),
            Row(
                Button("Apply Clip Settings", () =>
                {
                    AnimationMotion changed = Copy(motion);
                    changed.name = name.Text?.Trim() is { Length: > 0 } entered ? entered : motion.name;
                    changed.frameCount = (int)(frames.Value ?? motion.frameCount);
                    changed.sampleRate = (int)(rate.Value ?? motion.sampleRate);
                    changed.loop = loop.IsChecked == true;
                    ReplaceMotion(asset, changed);
                })
            ),
            Row(
                binding,
                Button("Add Scalar Track", () =>
                {
                    if (binding.Text?.Trim() is not { Length: > 0 } id)
                    {
                        ShowDiagnostic("Enter a binding ID.");
                        return;
                    }
                    AnimationMotion changed = Copy(motion);
                    changed.tracks =
                    [
                        ..motion.tracks,
                        new AnimationTrack(id, AnimationInterpolation.Linear, [new AnimationKeyframe(0f, default)])
                    ];
                    m_binding = NUMERIC_PREFIX + id;
                    ReplaceMotion(asset, changed);
                })
            )
        );
        controls.IsEnabled = canEdit;
        return controls;
    }

    private Control ExtensionProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationExtensionTrack? track,
        AnimationTrackEditor? editor,
        AvaloniaTimeline timeline,
        string binding,
        bool canEdit
    ) {
        Button command = Button("Add Key", AddKey);
        command.IsEnabled = canEdit && editor is not null;
        Button remove = Button("Delete Key", DeleteKey);
        remove.IsEnabled = canEdit;
        var span = new CheckBox { Content = "Exposure" };
        span.IsCheckedChanged += (
            _,
            _
        ) => timeline.showSpans = span.IsChecked == true;

        timeline.addRequested += AddKey;
        timeline.deleteRequested += DeleteKey;
        timeline.moveRequested += (
            id,
            frame
        ) =>
        {
            if (!canEdit || track is null || track.keys.Any(key => key.frame == frame && key.id != id))
            {
                m_refresh = true;
                return;
            }
            Publish(
                track.keys.Select(key => (
                    key.id == id
                    ? new AnimationExtensionKey { id = key.id, frame = frame, value = key.value }
                    : key
                )).ToArray()
            );
            m_playhead = frame;
        };
        StackPanel lower = Column(Row(command, remove, span));
        if (editor is not null && m_document is { } document)
        {
            var content = new EditorPanelContent();
            if (canEdit)
            {
                editor.BuildKeyPicker(content, value => m_newKey = value);
            }
            _ = Inno.Assets.Assets.TryLoad(document.assetID, out AnimationAsset? canonical);
            editor.BuildPreview(content, canonical, () => track?.Sample(m_playhead));
            lower.Children.Add(HostTrackContent(content));
        }
        return lower;

        void AddKey()
        {
            if (!canEdit || editor is null)
            {
                return;
            }
            AnimationExtensionKey[] current = track?.keys ?? [];
            AnimationExtensionKey? existing = current.FirstOrDefault(key => key.frame == m_playhead);
            var key = new AnimationExtensionKey { id = existing?.id ?? Guid.NewGuid(), frame = m_playhead, value = m_newKey };
            m_selectedKey = key.id;
            Publish([..current.Where(item => item.frame != m_playhead), key]);
        }

        void DeleteKey()
        {
            if (canEdit && track is not null && m_selectedKey != Guid.Empty)
            {
                Publish(track.keys.Where(key => key.id != m_selectedKey).ToArray());
                m_selectedKey = Guid.Empty;
            }
        }

        void Publish(AnimationExtensionKey[] keys)
        {
            AnimationMotion changed = Copy(motion);
            var replacement = new AnimationExtensionTrack { bindingId = binding, keys = keys.OrderBy(static key => key.frame).ToArray() };
            changed.extensionTracks = [..motion.extensionTracks.Where(item => item.bindingId != binding), replacement];
            ReplaceMotion(asset, changed);
        }
    }

    private Control NumericProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationTrack track,
        AvaloniaTimeline timeline,
        EditorTimelineKey[] keys,
        bool canEdit
    ) {
        AnimationValue sample = track.keyframes[0].value;
        NumericUpDown[] fields = Enumerable.Range(
            0,
            sample.kind switch
            {
                AnimationValueKind.Scalar => 1,
                AnimationValueKind.Vector2 => 2,
                AnimationValueKind.Vector3 => 3,
                _ => 4
            }
        ).Select(index => new NumericUpDown
        {
            Value = (decimal)(index switch { 0 => sample.x, 1 => sample.y, 2 => sample.z, _ => sample.w }),
            Increment = 0.1m
        }).ToArray();
        Button add = Button("Add Key", AddKey);
        Button delete = Button("Delete Key", DeleteKey);
        ComboBox interpolation = Picker(
            Enum.GetValues<AnimationInterpolation>().Select(item => new Choice<AnimationInterpolation>(item, item.ToString())),
            track.interpolation
        );
        interpolation.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (interpolation.SelectedItem is Choice<AnimationInterpolation> choice && choice.id != track.interpolation)
            {
                Publish(track.keyframes, choice.id);
            }
        };
        timeline.addRequested += AddKey;
        timeline.deleteRequested += DeleteKey;
        timeline.moveRequested += (
            id,
            frame
        ) =>
        {
            if (!canEdit)
            {
                return;
            }
            int index = Array.FindIndex(keys, key => key.id == id);
            if (index >= 0)
            {
                AnimationKeyframe[] moved = track.keyframes.ToArray();
                moved[index].time = (float)frame / motion.sampleRate;
                Publish(moved, track.interpolation);
            }
        };
        StackPanel controls = Column(
            Field("Interpolation", interpolation),
            Field("Value", Row(fields)),
            Row(add, delete, Button("Delete Track", () => Publish([], track.interpolation)))
        );
        controls.IsEnabled = canEdit;
        return controls;

        void AddKey()
        {
            if (!canEdit)
            {
                return;
            }
            float time = (float)m_playhead / motion.sampleRate;
            var value = new AnimationValue(sample.kind, Number(0), Number(1), Number(2), Number(3));
            Publish([..track.keyframes.Where(key => key.time != time), new AnimationKeyframe(time, value)], track.interpolation);
        }

        float Number(int index) => index < fields.Length ? (float)(fields[index].Value ?? 0m) : 0f;

        void DeleteKey()
        {
            if (canEdit && m_selectedKey != Guid.Empty)
            {
                int index = Array.FindIndex(keys, key => key.id == m_selectedKey);
                Publish(
                    track.keyframes.Where((
                        _,
                        i
                    ) => i != index).ToArray(),
                    track.interpolation
                );
            }
        }

        void Publish(
            AnimationKeyframe[] replacement,
            AnimationInterpolation rule
        ) {
            AnimationMotion changed = Copy(motion);
            changed.tracks = motion.tracks.Where(item => item.bindingId != track.bindingId).ToArray();
            if (replacement.Length > 0)
            {
                changed.tracks = [..changed.tracks, new AnimationTrack(track.bindingId, rule, replacement.OrderBy(static key => key.time))];
            }
            ReplaceMotion(asset, changed);
        }
    }

    private void ReplaceMotion(
        AnimationAsset asset,
        AnimationMotion changed
    ) => QueueEdit(new AnimationEdit { motions = asset.motions.Select(item => item.id == changed.id ? changed : item).ToArray() });

    private void TrackEditorsChanged()
    {
        RetireTrackContent();
        m_newKey = null;
        m_refresh = true;
    }

    private void AdvanceTrackContent() => m_trackControls?.Advance();

    private Control HostTrackContent(EditorPanelContent content)
    {
        content.Complete();
        m_trackControls = content;
        m_trackHost = new ContentControl { Content = AvaloniaContentControls.Create(content, m_interactions, m_resolveDrag) };
        return m_trackHost;
    }

    private void RetireTrackContent()
    {
        m_trackControls?.Retire();
        m_trackControls = null;
        if (m_trackHost is not null)
        {
            m_trackHost.Content = null;
            m_trackHost = null;
        }
    }

    private void AdvanceClip()
    {
        if (m_views.SelectedIndex != 0 || m_playbackMotion is not { } motion)
        {
            m_playing = false;
            return;
        }
        if (m_playing)
        {
            long now = Stopwatch.GetTimestamp();
            m_playTime += Stopwatch.GetElapsedTime(m_playTimestamp, now).TotalSeconds;
            m_playTimestamp = now;
            m_playhead = motion.FrameAt(m_playTime);
            m_playing = motion.loop || m_playTime < motion.duration;
        }
        UpdateClipCursor();
    }

    private void UpdateClipCursor()
    {
        m_timeline?.SetCursor(m_playhead, m_selectedKey);
        if (m_frameLabel is not null)
        {
            m_frameLabel.Text = $"Frame {m_playhead}";
        }
        if (m_clipPlayButton is not null)
        {
            m_clipPlayButton.Content = m_playing ? "Pause" : "Play";
        }
    }

    private static EditorTimelineKey[] BuildTimelineKeys(
        AnimationMotion motion,
        AnimationExtensionTrack? extensionTrack,
        AnimationTrack? numberTrack
    ) {
        if (extensionTrack is not null)
        {
            AnimationExtensionKey[] entries = extensionTrack.keys;
            var spans = new EditorTimelineKey[entries.Length];
            for (int i = 0; i < entries.Length; i++)
            {
                AnimationExtensionKey key = entries[i];
                int nextFrame = i + 1 < entries.Length ? entries[i + 1].frame : motion.frameCount;
                spans[i] = new EditorTimelineKey(key.id, key.frame, key.value is null ? null : nextFrame);
            }
            return spans;
        }
        if (numberTrack is null)
        {
            return [];
        }
        return numberTrack.keyframes.Select(key => new EditorTimelineKey(
            Guid.NewGuid(),
            Math.Clamp((int)Math.Round((double)key.time * motion.sampleRate), 0, motion.frameCount - 1)
        )).ToArray();
    }

    private static AnimationMotion Copy(AnimationMotion motion)
        => new()
    {
        id = motion.id,
        name = motion.name,
        sampleRate = motion.sampleRate,
        frameCount = motion.frameCount,
        loop = motion.loop,
        tracks = motion.tracks,
        extensionTracks = motion.extensionTracks,
        events = motion.events
    };
}
