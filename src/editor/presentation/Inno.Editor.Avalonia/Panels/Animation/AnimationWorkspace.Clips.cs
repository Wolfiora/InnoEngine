using System;
using System.Collections.Generic;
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

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private const string NUMERIC_PREFIX = "numeric/";
    private readonly List<TrackInspectorContent> m_trackContent = [];
    private AvaloniaTimeline? m_timeline;
    private ScrollViewer? m_trackScroll;
    private TextBlock? m_frameLabel;
    private Button? m_clipPlayButton;
    private Action? m_refreshClipValues;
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
                m_inspectOnRefresh = true;
            }
        };
        var menu = new ContextMenu();
        menu.Items.Add(
            AnimationMenuItem("New Clip", () =>
            {
                var added = new AnimationMotion();
                QueueEdit(new AnimationEdit { motions = [..asset.motions, added] }, () => OpenClip(added.id, m_clipParentTree));
            }, canEdit)
        );
        WrapPanel tools = CanvasToolbar(clips);
        if (asset.FindBlendTree(m_clipParentTree) is { } parent)
        {
            tools.Children.Insert(0, Button($"‹ {parent.name}", () => OpenBlendTree(parent.id, m_treeState)));
        }
        var view = new Grid { ContextMenu = menu, Children = { tools } };
        view.Bind(Panel.BackgroundProperty, new DynamicResourceExtension("EditorCanvasBrush"));
        if (motion is null)
        {
            ResetClipView();
            PresentInspection(
                new AnimationInspectionTarget(m_document!.documentID, mode, Guid.Empty),
                null,
                null,
                null,
                AvaloniaInspectorControls.CreateInspectorSection(
                    "Clip",
                    new TextBlock { Text = "Create a clip from the Timeline context menu.", Classes = { "secondary" } }
                )
            );
            return view;
        }

        AnimationTrackEditor[] editors = m_documents?.trackEditors.ToArray() ?? [];
        Choice<string>[] bindings =
        [
            ..motion.extensionTracks.Select(track => new Choice<string>(track.bindingId, TrackLabel(track.bindingId))),
            ..motion.tracks.Select(track => (
                new Choice<string>(NUMERIC_PREFIX + track.bindingId, TrackLabel(track.bindingId))
            ))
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
        Button play = PlaybackToggle(
            () => m_playing,
            () =>
            {
                m_playing = true;
                m_playTimestamp = Stopwatch.GetTimestamp();
                if (!motion.loop && m_playhead == motion.frameCount - 1)
                {
                    m_playhead = 0;
                }
                m_playTime = (double)m_playhead / motion.sampleRate;
            },
            () => m_playing = false
        );
        MenuItem remove = AnimationMenuItem("Delete Clip", () =>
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
        }, canEdit);
        tools.Children.Add(play);
        tools.Children.Add(m_frameLabel);
        menu.Items.Add(TrackMenu(asset, motion, editors, canEdit));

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
            InspectCurrentView();
        };
        timeline.selected += key =>
        {
            m_playing = false;
            m_selectedKey = key;
            m_playhead = active!.keys.First(item => item.id == key).frame;
            InspectCurrentView();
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

        m_refreshClipValues = null;
        Control? details = null;
        Control? preview = null;
        var edits = new InspectionEdits();
        if (active is { numeric: { } numberTrack })
        {
            details = NumericProperties(asset, motion, numberTrack, timeline, active.keys, menu, canEdit, edits);
        }
        else if (active is not null)
        {
            AnimationTrackEditor? editor = editors.FirstOrDefault(item => item.bindingID == active.binding.id);
            (details, preview) = ExtensionProperties(asset, motion, active, editor, timeline, tools, menu, canEdit);
        }
        Control settings = AvaloniaInspectorControls.CreateInspectorSection(
            "Clip Settings",
            ClipProperties(asset, motion, canEdit, edits),
            menu: canEdit ? new MenuFlyout { Items = { remove } } : null
        );
        Control[] sections = active is null || details is null
                             ? [settings]
                             :
                             [
                                 AvaloniaInspectorControls.CreateInspectorSection(
                                     active.binding.label,
                                     details,
                                     menu: TrackCommands(asset, motion, active.numeric, active.extension, canEdit)
                                 ),
                                 settings
                             ];
        PresentInspection(
            new AnimationInspectionTarget(m_document!.documentID, mode, motion.id, m_selectedKey, active?.binding.id, m_playhead),
            canEdit ? edits : null,
            null,
            preview ?? PreviewMessage("No visual track selected"),
            null,
            sections
        );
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
        Grid.SetRow(scroll, 1);
        view.RowDefinitions = new RowDefinitions("Auto,*");
        view.Children.Add(scroll);
        return view;

        void SelectLane(
            int row,
            EditorTimelineKey? key
        ) {
            if (row == activeRow)
            {
                InspectCurrentView();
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
            m_inspectOnRefresh = true;
        }
    }

    private Control ClipProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        bool canEdit,
        InspectionEdits edits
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
        edits.fields.Add(edit =>
        {
            string clipName = NameOr(name, motion.name);
            int frameCount = (int)(frames.Value ?? motion.frameCount);
            int sampleRate = (int)(rate.Value ?? motion.sampleRate);
            bool loops = loop.IsChecked == true;
            if (clipName != motion.name || frameCount != motion.frameCount || sampleRate != motion.sampleRate || loops != motion.loop)
            {
                AnimationMotion changed = Copy((edit.motions ?? asset.motions).First(item => item.id == motion.id));
                changed.name = clipName;
                changed.frameCount = frameCount;
                changed.sampleRate = sampleRate;
                changed.loop = loops;
                SetEditedMotion(edit, asset, changed);
            }
        });
        Control controls = Column(
            Field("Name", name),
            Field("Frames", frames),
            Field("Frames per second", rate),
            Field("Loop", loop)
        );
        controls.IsEnabled = canEdit;
        return controls;
    }

    private void AddScalarTrack(
        AnimationAsset asset,
        AnimationMotion motion
    ) {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }
        var binding = new TextBox { PlaceholderText = "Binding ID" };
        AutomationProperties.SetName(binding, "Binding ID");
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        var accept = new Button { Content = "Add", IsDefault = true, IsEnabled = false };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { cancel, accept }
        };
        var dialog = new Window
        {
            Title = "Add Scalar Track",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = { binding, buttons } }
        };
        dialog.Opened += (
            _,
            _
        ) => binding.Focus();
        binding.TextChanged += (
            _,
            _
        ) => accept.IsEnabled = !string.IsNullOrWhiteSpace(binding.Text);
        cancel.Click += (
            _,
            _
        ) => dialog.Close();
        accept.Click += (
            _,
            _
        ) =>
        {
            if (binding.Text?.Trim() is not { Length: > 0 } id)
            {
                return;
            }
            dialog.Close();
            if (!ReferenceEquals(m_asset, asset) || mode != AnimationEditorMode.Timeline || m_clipID != motion.id)
            {
                return;
            }
            if (FindTrackEditor(id) is null)
            {
                AddNumericTrack(asset, motion, id, default);
            }
        };
        m_showModal(dialog, owner);
    }

    private void AddNumericTrack(
        AnimationAsset asset,
        AnimationMotion motion,
        string binding,
        AnimationValue initialValue
    ) {
        if (!CanAddTrack(motion, binding))
        {
            return;
        }
        AnimationMotion changed = Copy(motion);
        changed.tracks =
        [
            ..motion.tracks,
            new AnimationTrack(binding, AnimationInterpolation.Linear, [new AnimationKeyframe(0f, initialValue)])
        ];
        SelectAddedTrack(asset, changed, NUMERIC_PREFIX + binding);
    }

    private (Control? details, Control? preview) ExtensionProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        ClipLane lane,
        AnimationTrackEditor? editor,
        AvaloniaTimeline timeline,
        WrapPanel tools,
        ContextMenu menu,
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
        AddKeyCommands(menu, AddKey, DeleteKey, canAdd, canEdit);
        tools.Children.Add(span);

        timeline.addRequested += AddKey;
        timeline.deleteRequested += DeleteKey;
        if (editor is not null)
        {
            if (canEdit && track is not null && editor.transitionModes.Count > 0)
            {
                var transitions = new MenuItem { Header = "Transition to Next Key" };
                transitions.Items.Add(AnimationMenuItem("Hold", () => SetTransition(null)));
                foreach ((string id, string label) in editor.transitionModes)
                {
                    transitions.Items.Add(AnimationMenuItem(label, () => SetTransition(id)));
                }
                menu.Opened += (
                    _,
                    _
                ) => transitions.IsEnabled = Array.FindIndex(track.keys, key => key.id == m_selectedKey) is var index
                                             && index >= 0 && index + 1 < track.keys.Length;
                menu.Items.Add(transitions);
            }
            Control? picker = canEdit ? HostTrackContent(content => editor.BuildKeyPicker(content, value => m_newKey = value)) : null;
            Control preview = ClipTrackPreview(editor, () =>
            {
                if (track is null)
                {
                    return default;
                }
                if (m_playing && motion.TrySampleExtensionSegment(lane.binding.id, m_playTime, out AnimationExtensionSegment segment))
                {
                    return segment;
                }
                return track.SampleSegment(m_playhead);
            });
            return (picker, preview);
        }
        return (new TextBlock { Text = "This track’s editor is unavailable.", TextWrapping = TextWrapping.Wrap }, null);

        void AddKey()
        {
            if (!canAdd)
            {
                return;
            }
            AnimationExtensionKey[] current = track?.keys ?? [];
            AnimationExtensionKey? existing = current.FirstOrDefault(key => key.frame == m_playhead);
            var key = new AnimationExtensionKey
            {
                id = existing?.id ?? Guid.NewGuid(),
                frame = m_playhead,
                value = m_newKey,
                outgoingTransitionID = existing?.outgoingTransitionID
            };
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

        void SetTransition(string? transition)
        {
            if (track is null)
            {
                return;
            }
            int index = Array.FindIndex(track.keys, key => key.id == m_selectedKey);
            if (index < 0 || index + 1 >= track.keys.Length || track.keys[index].outgoingTransitionID == transition)
            {
                return;
            }
            AnimationExtensionKey[] keys = track.keys.ToArray();
            AnimationExtensionKey selected = keys[index];
            keys[index] = new AnimationExtensionKey
            {
                id = selected.id,
                frame = selected.frame,
                value = selected.value,
                outgoingTransitionID = transition
            };
            ReplaceExtensionTrack(asset, motion, lane.binding.id, keys);
        }
    }

    private Control ClipTrackPreview(
        AnimationTrackEditor editor,
        Func<AnimationExtensionSegment> sample,
        bool pinned = false
    ) {
        Guid assetID = m_document!.assetID;
        return HostTrackContent(content =>
        {
            _ = Inno.Assets.Assets.TryLoad(assetID, out AnimationAsset? canonical);
            editor.BuildSegmentPreview(content, canonical, sample);
        }, pinned);
    }

    private Control NumericProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationTrack track,
        AvaloniaTimeline timeline,
        EditorTimelineKey[] keys,
        ContextMenu menu,
        bool canEdit,
        InspectionEdits edits
    ) {
        StackPanel result = NumericTrackFields(
            asset,
            motion,
            track,
            keys,
            () => m_selectedKey,
            () => m_playhead,
            canEdit,
            edits,
            out Action refresh,
            out Func<AnimationValue> readValue
        );
        AddKeyCommands(menu, AddKey, DeleteKey, canEdit, canEdit);
        m_refreshClipValues = refresh;
        timeline.addRequested += AddKey;
        timeline.deleteRequested += DeleteKey;
        return result;

        void AddKey()
        {
            if (!canEdit)
            {
                return;
            }
            float time = (float)m_playhead / motion.sampleRate;
            m_selectedKey = NumericKeyID(time, 0);
            AnimationKeyframe previous = track.keyframes.FirstOrDefault(item => item.time == time);
            var key = new AnimationKeyframe(time, readValue())
            {
                outgoingInterpolation = previous.outgoingInterpolation,
                outgoingCurve = previous.outgoingCurve
            };
            Publish([..track.keyframes.Where(item => item.time != time), key], track.interpolation);
        }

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

    private Control PinnedNumericProperties(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationTrack track,
        Guid key,
        int frame,
        bool canEdit,
        InspectionEdits edits
    ) => NumericTrackFields(
        asset,
        motion,
        track,
        BuildTimelineKeys(motion, null, track),
        () => key,
        () => frame,
        canEdit,
        edits,
        out _,
        out _
    );

    private StackPanel NumericTrackFields(
        AnimationAsset asset,
        AnimationMotion motion,
        AnimationTrack track,
        EditorTimelineKey[] keys,
        Func<Guid> selectedKey,
        Func<int> playhead,
        bool canEdit,
        InspectionEdits edits,
        out Action refresh,
        out Func<AnimationValue> readValue
    ) {
        AnimationValueKind kind = track.keyframes[0].value.kind;
        NumericUpDown[] fields = Enumerable.Range(
            0,
            kind switch
            {
                AnimationValueKind.Scalar => 1,
                AnimationValueKind.Vector2 => 2,
                AnimationValueKind.Vector3 => 3,
                _ => 4
            }
        ).Select(_ => new NumericUpDown { Increment = 0.1m }).ToArray();
        var keyLabel = new TextBlock { Classes = { "secondary" } };
        Guid previousKey = Guid.Empty;
        int previousFrame = -1;
        ComboBox interpolation = Picker(
            Enum.GetValues<AnimationInterpolation>()
                .Where(item => item != AnimationInterpolation.CubicBezier)
                .Select(item => new Choice<AnimationInterpolation>(item, InterpolationLabel(item))),
            track.interpolation
        );
        Choice<AnimationInterpolation?>[] segmentRules =
        [
            new Choice<AnimationInterpolation?>(null, "Track Default"),
            ..Enum.GetValues<AnimationInterpolation>().Select(item => new Choice<AnimationInterpolation?>(item, InterpolationLabel(item)))
        ];
        ComboBox outgoing = Picker(segmentRules, (AnimationInterpolation?)null);
        var curveEditor = new AnimationCurveEditor { Height = 124, IsVisible = false };
        AutomationProperties.SetName(curveEditor, "Interpolation curve");
        ToolTip.SetTip(curveEditor, "Drag the two handles. Horizontal is segment time. Vertical is interpolation progress.");
        outgoing.SelectionChanged += (
            _,
            _
        ) => curveEditor.IsVisible = (outgoing.SelectedItem as Choice<AnimationInterpolation?>)?.id == AnimationInterpolation.CubicBezier;
        StackPanel segment = Column(Field("To Next Key", outgoing), curveEditor);
        edits.fields.Add(edit =>
        {
            AnimationInterpolation rule = (interpolation.SelectedItem as Choice<AnimationInterpolation>)?.id ?? track.interpolation;
            int index = Array.FindIndex(keys, key => key.id == selectedKey());
            AnimationKeyframe[] updated = track.keyframes;
            if (index >= 0)
            {
                AnimationValue previous = updated[index].value;
                var replacement = new AnimationValue(
                    kind,
                    ReadComponent(0, previous.x),
                    ReadComponent(1, previous.y),
                    ReadComponent(2, previous.z),
                    ReadComponent(3, previous.w)
                );
                AnimationInterpolation? outgoingRule = segment.IsVisible
                                                       ? (outgoing.SelectedItem as Choice<AnimationInterpolation?>)?.id
                                                       : updated[index].outgoingInterpolation;
                AnimationBezierCurve? outgoingCurve = segment.IsVisible
                                                      ? outgoingRule == AnimationInterpolation.CubicBezier ? curveEditor.curve : null
                                                      : updated[index].outgoingCurve;
                if (!replacement.Equals(previous) || outgoingRule != updated[index].outgoingInterpolation
                    || outgoingCurve != updated[index].outgoingCurve
                ) {
                    updated = updated.ToArray();
                    updated[index].value = replacement;
                    updated[index].outgoingInterpolation = outgoingRule;
                    updated[index].outgoingCurve = outgoingCurve;
                }
            }
            if (!ReferenceEquals(updated, track.keyframes) || rule != track.interpolation)
            {
                AnimationMotion current = (edit.motions ?? asset.motions).First(item => item.id == motion.id);
                SetEditedMotion(edit, asset, WithNumericTrack(current, track.bindingId, rule, updated));
            }
        });
        StackPanel controls = Column(
            keyLabel,
            Field("Track Default", interpolation),
            segment,
            Field("Value", Row(fields))
        );
        controls.IsEnabled = canEdit;
        Refresh();
        refresh = Refresh;
        readValue = Read;
        return controls;

        void Refresh()
        {
            Guid selection = selectedKey();
            int frame = playhead();
            if (selection == previousKey && frame == previousFrame)
            {
                return;
            }
            previousKey = selection;
            previousFrame = frame;
            int index = Array.FindIndex(keys, key => key.id == selection);
            segment.IsVisible = index >= 0 && index + 1 < keys.Length && track.keyframes[index].time < track.keyframes[index + 1].time;
            outgoing.SelectedItem = segment.IsVisible
                                    ? segmentRules.FirstOrDefault(item => item.id == track.keyframes[index].outgoingInterpolation)
                                    : segmentRules[0];
            curveEditor.curve = segment.IsVisible && track.keyframes[index].outgoingCurve is { } curve
                                ? curve
                                : new AnimationBezierCurve { x1 = 0.25f, y1 = 0.25f, x2 = 0.75f, y2 = 0.75f };
            AnimationValue value;
            if (index >= 0)
            {
                value = track.keyframes[index].value;
            }
            else
            {
                _ = motion.TrySampleValue(track.bindingId, (double)frame / motion.sampleRate, out value);
            }
            for (int i = 0; i < fields.Length; i++)
            {
                float component = i switch { 0 => value.x, 1 => value.y, 2 => value.z, _ => value.w };
                fields[i].Value = FieldValue(component);
            }
            keyLabel.Text = index >= 0 ? $"Key at frame {keys[index].frame}" : $"Frame {frame}";
        }

        AnimationValue Read() => new(kind, Number(0), Number(1), Number(2), Number(3));
        float Number(int index) => index < fields.Length ? (float)(fields[index].Value ?? 0m) : 0f;
        float ReadComponent(
            int index,
            float current
        ) => index < fields.Length ? NumberOr(fields[index], current) : current;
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
            moved[index] = new AnimationExtensionKey
            {
                id = id,
                frame = frame,
                value = moved[index].value,
                outgoingTransitionID = moved[index].outgoingTransitionID
            };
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
    ) => ReplaceMotion(asset, WithNumericTrack(motion, binding, rule, keys));

    private void ReplaceMotion(
        AnimationAsset asset,
        AnimationMotion changed
    ) => QueueEdit(new AnimationEdit { motions = asset.motions.Select(item => item.id == changed.id ? changed : item).ToArray() });

    private void TrackEditorsChanged() => ReleaseDraftPresentation();

    private void AdvanceTrackContent()
    {
        foreach (TrackInspectorContent content in m_trackContent)
        {
            content.Advance();
        }
        foreach (TrackInspectorContent content in m_pinnedTrackContent)
        {
            content.Advance();
        }
    }

    private Control HostTrackContent(
        Action<EditorPanelContent> build,
        bool pinned = false
    ) {
        var content = new TrackInspectorContent(m_interactions, m_resolveDrag, build);
        (pinned ? m_pinnedTrackContent : m_trackContent).Add(content);
        return content;
    }

    private void RetireTrackContent()
    {
        foreach (TrackInspectorContent content in m_trackContent)
        {
            content.Dispose();
        }
        m_trackContent.Clear();
    }

    private void AdvanceClip()
    {
        if (mode != AnimationEditorMode.Timeline || m_playbackMotion is not { } motion)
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
        m_refreshClipValues = null;
        m_playbackMotion = null;
        m_playing = false;
    }

    private void UpdateClipCursor()
    {
        m_timeline?.SetCursor(m_playhead, m_selectedKey);
        m_refreshClipValues?.Invoke();
        if (m_frameLabel is not null)
        {
            m_frameLabel.Text = $"Frame {m_playhead}";
        }
        if (m_clipPlayButton is not null)
        {
            UpdatePlaybackToggle(m_clipPlayButton, m_playing);
        }
    }

    private static string InterpolationLabel(AnimationInterpolation rule)
        => rule switch
    {
        AnimationInterpolation.EaseIn => "Ease In",
        AnimationInterpolation.EaseOut => "Ease Out",
        AnimationInterpolation.SmoothStep => "Ease In and Out",
        AnimationInterpolation.CubicBezier => "Custom Curve",
        _ => rule.ToString()
    };

    private static AnimationMotion WithNumericTrack(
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
        return changed;
    }

    private static void SetEditedMotion(
        AnimationEdit edit,
        AnimationAsset asset,
        AnimationMotion changed
    ) {
        edit.motions ??= asset.motions.ToArray();
        int index = Array.FindIndex(edit.motions, item => item.id == changed.id);
        edit.motions[index] = changed;
    }

    private static void AddKeyCommands(
        ContextMenu menu,
        Action add,
        Action delete,
        bool canAdd,
        bool canDelete
    ) {
        menu.Items.Add(new Separator());
        menu.Items.Add(AnimationMenuItem("Add Key", add, canAdd));
        menu.Items.Add(AnimationMenuItem("Delete Key", delete, canDelete));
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
