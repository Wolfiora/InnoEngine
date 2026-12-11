using System;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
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
    private ScrollViewer? m_trackScroll;
    private TextBlock? m_frameLabel;
    private Button? m_clipPlayButton;
    private AnimationExtensionValue? m_newKey;
    private AnimationMotion? m_playbackMotion;
    private Guid m_clipID;
    private Guid m_selectedKey;
    private int m_playhead;
    private string m_binding = string.Empty;
    private bool m_playing;
    private bool m_showExposure;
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
            ResetClipView();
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
        var lanes = new ClipLane[bindings.Length];
        for (int i = 0; i < lanes.Length; i++)
        {
            Choice<string> item = bindings[i];
            AnimationExtensionTrack? extension = motion.extensionTracks.FirstOrDefault(track => track.bindingId == item.id);
            AnimationTrack? numeric = motion.tracks.FirstOrDefault(track => NUMERIC_PREFIX + track.bindingId == item.id);
            lanes[i] = new ClipLane(item, extension, numeric, BuildTimelineKeys(motion, extension, numeric));
        }
        int activeRow = Array.FindIndex(lanes, lane => lane.binding.id == m_binding);
        if (activeRow < 0)
        {
            activeRow = lanes.Length > 0 ? 0 : -1;
            m_binding = activeRow < 0 ? string.Empty : lanes[activeRow].binding.id;
            m_newKey = null;
        }
        ClipLane? active = activeRow < 0 ? null : lanes[activeRow];

        m_playhead = Math.Clamp(m_playhead, 0, motion.frameCount - 1);
        Vector offset = m_playbackMotion?.id == motion.id ? m_trackScroll?.Offset ?? default : default;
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
        var settings = new Button
        {
            Content = "Clip Settings",
            Flyout = new Flyout
            {
                Content = new ScrollViewer
                {
                    MinWidth = 240,
                    MaxHeight = 360,
                    HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                    Content = Column(ClipProperties(asset, motion, canEdit), Row(newClip, remove))
                }
            }
        };
        WrapPanel tools = Row(clips, play, m_frameLabel);
        play.Classes.Add("toolbar");
        play.MinWidth = 50;
        settings.Classes.Add("toolbar");
        tools.Margin = INSET;
        SetDock(tools, DockEdge.Top);

        bool refocusTimeline = m_timeline?.GetView<Control>().IsFocused == true;
        var timeline = new AvaloniaTimeline(motion.frameCount, lanes.Select(static lane => lane.keys).ToArray(), activeRow);
        m_timeline = timeline;
        if (active?.keys.Any(key => key.id == m_selectedKey) != true)
        {
            m_selectedKey = Guid.Empty;
        }
        timeline.SetCursor(m_playhead, m_selectedKey);
        timeline.scrubbed += frame =>
        {
            m_playing = false;
            m_playhead = frame;
        };
        timeline.selected += key =>
        {
            m_playing = false;
            m_selectedKey = key;
            m_playhead = active!.keys.First(item => item.id == key).frame;
        };
        timeline.rowSelected += SelectLane;
        timeline.rowMoveRequested += (
            row,
            key,
            frame
        ) =>
        {
            if (canEdit)
            {
                MoveClipKey(asset, motion, lanes[row], key, frame);
            }
        };

        Control? details = null;
        if (active is { numeric: { } numberTrack })
        {
            details = NumericProperties(asset, motion, numberTrack, timeline, active.keys, tools, canEdit);
        }
        else if (active is not null)
        {
            AnimationTrackEditor? editor = editors.FirstOrDefault(item => item.bindingID == active.binding.id);
            details = ExtensionProperties(asset, motion, active, editor, timeline, tools, canEdit);
        }
        tools.Children.Add(settings);
        play.SetValue(AutomationProperties.NameProperty, "Play or pause preview");
        m_clipPlayButton = play;
        UpdateClipCursor();

        Control canvas = timeline.GetView<Control>();
        var trackList = new StackPanel();
        for (int i = 0; i < lanes.Length; i++)
        {
            int row = i;
            string label = lanes[i].binding.label;
            Button track = Button(label, () =>
            {
                _ = canvas.Focus();
                SelectLane(row, null);
            });
            track.Classes.Add("toolbar");
            track.Height = AvaloniaTimelineCanvas.ROW_HEIGHT;
            track.MinHeight = 0;
            track.Padding = new Thickness(10, 0);
            track.HorizontalAlignment = HorizontalAlignment.Stretch;
            track.HorizontalContentAlignment = HorizontalAlignment.Left;
            track.CornerRadius = new CornerRadius(0);
            track.Content = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(track, label);
            AutomationProperties.SetName(track, label);
            if (i == activeRow)
            {
                track.Bind(BackgroundProperty, new DynamicResourceExtension("EditorSceneRowBrush"));
            }
            trackList.Children.Add(track);
        }
        var trackTitle = new TextBlock
        {
            Text = "Tracks",
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        trackTitle.Bind(TextBlock.ForegroundProperty, new DynamicResourceExtension("EditorSecondaryTextBrush"));
        var trackHeader = new Border
        {
            Height = AvaloniaTimelineCanvas.RULER_HEIGHT,
            BorderThickness = new Thickness(0, 0, 1, 1),
            Child = trackTitle
        };
        trackHeader.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("EditorDividerBrush"));
        var trackColumn = new Border
        {
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new StackPanel { Children = { trackHeader, trackList } }
        };
        trackColumn.Bind(Border.BorderBrushProperty, new DynamicResourceExtension("EditorDividerBrush"));
        var sheet = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("2*,5*"),
            MinHeight = AvaloniaTimelineCanvas.RULER_HEIGHT + Math.Max(1, lanes.Length) * AvaloniaTimelineCanvas.ROW_HEIGHT,
            Children = { trackColumn, canvas }
        };
        sheet.ColumnDefinitions[0].MaxWidth = 205;
        Grid.SetColumn(canvas, 1);
        var scroll = new ScrollViewer
        {
            Content = sheet,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        m_trackScroll = scroll;
        scroll.Loaded += (
            _,
            _
        ) =>
        {
            scroll.Offset = offset;
            if (refocusTimeline)
            {
                _ = canvas.Focus();
            }
        };
        var upper = new DockPanel { Children = { tools, scroll } };
        return details is null ? upper : Split(upper, details);

        void SelectLane(
            int row,
            EditorTimelineKey? key
        ) {
            if (row == activeRow)
            {
                return;
            }
            m_binding = lanes[row].binding.id;
            m_selectedKey = key?.id ?? Guid.Empty;
            m_newKey = null;
            if (key is { } selected)
            {
                m_playing = false;
                m_playhead = selected.frame;
            }
            m_refresh = true;
        }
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
        ClipLane lane,
        AnimationTrackEditor? editor,
        AvaloniaTimeline timeline,
        WrapPanel tools,
        bool canEdit
    ) {
        AnimationExtensionTrack? track = lane.extension;
        bool canAdd = canEdit && editor is not null;
        var span = new CheckBox { Content = "Exposure", IsChecked = m_showExposure };
        timeline.showSpans = m_showExposure;
        span.IsCheckedChanged += (
            _,
            _
        ) => timeline.showSpans = m_showExposure = span.IsChecked == true;
        AddKeyTools(tools, AddKey, DeleteKey, canAdd, canEdit);
        tools.Children.Add(span);

        timeline.addRequested += AddKey;
        timeline.deleteRequested += DeleteKey;
        if (editor is not null && m_document is { } document)
        {
            var content = new EditorPanelContent();
            if (canEdit)
            {
                editor.BuildKeyPicker(content, value => m_newKey = value);
            }
            _ = Inno.Assets.Assets.TryLoad(document.assetID, out AnimationAsset? canonical);
            editor.BuildPreview(content, canonical, () => track?.Sample(m_playhead));
            return HostTrackContent(content);
        }
        return new TextBlock { Text = "This track’s editor is unavailable.", TextWrapping = TextWrapping.Wrap };

        void AddKey()
        {
            if (!canAdd)
            {
                return;
            }
            AnimationExtensionKey[] current = track?.keys ?? [];
            AnimationExtensionKey? existing = current.FirstOrDefault(key => key.frame == m_playhead);
            var key = new AnimationExtensionKey { id = existing?.id ?? Guid.NewGuid(), frame = m_playhead, value = m_newKey };
            m_selectedKey = key.id;
            ReplaceExtensionTrack(asset, motion, lane.binding.id, [..current.Where(item => item.frame != m_playhead), key]);
        }

        void DeleteKey()
        {
            if (canEdit && track is not null && m_selectedKey != Guid.Empty)
            {
                ReplaceExtensionTrack(asset, motion, lane.binding.id, track.keys.Where(key => key.id != m_selectedKey).ToArray());
                m_selectedKey = Guid.Empty;
            }
        }
    }

    private Control NumericProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationTrack track,
        AvaloniaTimeline timeline,
        EditorTimelineKey[] keys,
        WrapPanel tools,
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
        AddKeyTools(tools, AddKey, DeleteKey, canEdit, canEdit);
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
        StackPanel controls = Column(
            Field("Interpolation", interpolation),
            Field("Value", Row(fields)),
            Row(Button("Delete Track", () => Publish([], track.interpolation)))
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
            m_selectedKey = NumericKeyID(time, 0);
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
        ) => ReplaceNumericTrack(asset, motion, track.bindingId, rule, replacement);
    }

    private void MoveClipKey(
        AnimationAsset asset,
        AnimationMotion motion,
        ClipLane lane,
        Guid id,
        int frame
    ) {
        if (lane.numeric is { } numeric)
        {
            int index = Array.FindIndex(lane.keys, key => key.id == id);
            if (index >= 0)
            {
                AnimationKeyframe[] moved = numeric.keyframes.ToArray();
                moved[index].time = (float)frame / motion.sampleRate;
                int occurrence = moved.Take(index).Count(key => key.time == moved[index].time);
                m_selectedKey = NumericKeyID(moved[index].time, occurrence);
                m_playhead = frame;
                ReplaceNumericTrack(asset, motion, numeric.bindingId, numeric.interpolation, moved);
            }
        }
        else if (lane.extension is { } track && !track.keys.Any(key => key.frame == frame && key.id != id))
        {
            AnimationExtensionKey[] moved = track.keys.ToArray();
            int index = Array.FindIndex(moved, key => key.id == id);
            if (index < 0)
            {
                return;
            }
            moved[index] = new AnimationExtensionKey { id = id, frame = frame, value = moved[index].value };
            m_playhead = frame;
            ReplaceExtensionTrack(asset, motion, lane.binding.id, moved);
        }
    }

    private void ReplaceExtensionTrack(
        AnimationAsset asset,
        AnimationMotion motion,
        string binding,
        AnimationExtensionKey[] keys
    ) {
        AnimationMotion changed = Copy(motion);
        var replacement = new AnimationExtensionTrack { bindingId = binding, keys = keys.OrderBy(static key => key.frame).ToArray() };
        if (motion.extensionTracks.Any(track => track.bindingId == binding))
        {
            changed.extensionTracks = motion.extensionTracks.Select(track => track.bindingId == binding ? replacement : track).ToArray();
        }
        else
        {
            changed.extensionTracks = [..motion.extensionTracks, replacement];
        }
        ReplaceMotion(asset, changed);
    }

    private void ReplaceNumericTrack(
        AnimationAsset asset,
        AnimationMotion motion,
        string binding,
        AnimationInterpolation rule,
        AnimationKeyframe[] keys
    ) {
        AnimationMotion changed = Copy(motion);
        if (keys.Length == 0)
        {
            changed.tracks = motion.tracks.Where(item => item.bindingId != binding).ToArray();
        }
        else
        {
            var replacement = new AnimationTrack(binding, rule, keys.OrderBy(static key => key.time));
            changed.tracks = motion.tracks.Select(track => track.bindingId == binding ? replacement : track).ToArray();
        }
        ReplaceMotion(asset, changed);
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

    private void ResetClipView()
    {
        m_timeline = null;
        m_trackScroll = null;
        m_frameLabel = null;
        m_clipPlayButton = null;
        m_playbackMotion = null;
        m_playing = false;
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

    private static void AddKeyTools(
        WrapPanel tools,
        Action add,
        Action delete,
        bool canAdd,
        bool canDelete
    ) {
        Button addKey = Button("Add Key", add);
        Button deleteKey = Button("Delete Key", delete);
        addKey.IsEnabled = canAdd;
        deleteKey.IsEnabled = canDelete;
        addKey.Classes.Add("toolbar");
        deleteKey.Classes.Add("toolbar");
        tools.Children.Add(addKey);
        tools.Children.Add(deleteKey);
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
        var keys = new EditorTimelineKey[numberTrack.keyframes.Length];
        float previous = float.NaN;
        int occurrence = 0;
        for (int i = 0; i < keys.Length; i++)
        {
            float time = numberTrack.keyframes[i].time;
            occurrence = time == previous ? occurrence + 1 : 0;
            keys[i] = new EditorTimelineKey(
                NumericKeyID(time, occurrence),
                Math.Clamp((int)Math.Round((double)time * motion.sampleRate), 0, motion.frameCount - 1)
            );
            previous = time;
        }
        return keys;
    }

    private static Guid NumericKeyID(
        float time,
        int occurrence
    ) => new(BitConverter.SingleToInt32Bits(time == 0f ? 0f : time), 0, 0, BitConverter.GetBytes((long)occurrence + 1));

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

    private sealed record ClipLane(
        Choice<string> binding,
        AnimationExtensionTrack? extension,
        AnimationTrack? numeric,
        EditorTimelineKey[] keys
    );
}
