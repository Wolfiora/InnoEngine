using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Inno.Animation;
using Inno.Core.Graphs;
using Inno.Editor.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private static readonly Guid ANY_STATE = new("fffffffe-166d-48b1-b6e8-6844e4582672");
    private AvaloniaStateGraph? m_graph;
    private Decorator? m_graphHost;
    private ContentControl? m_stateInspector;
    private Action? m_advanceStatePreview;
    private InspectionEdits? m_stateEdits;
    private Guid m_clipParentTree;

    private Control StateMachine(
        AnimationAsset asset,
        bool canEdit
    ) {
        m_graphHost?.Child = null;
        bool first = m_graph is null;
        if (m_graph is null)
        {
            m_graph = new AvaloniaStateGraph();
            m_graph.selectionChanged += () => RefreshStateInspector(publish: true);
            m_graph.transitionRequested += AddTransition;
            m_graph.moveNodes = MoveStates;
            m_graph.nodeOpened += OpenStateMotion;
            m_graph.GetView<Control>().ContextRequested += OnStateGraphContextRequested;
        }
        AvaloniaStateGraph graph = m_graph;
        graph.canEdit = canEdit;
        graph.Present(
            [
                new AvaloniaStateGraphNode(ANY_STATE, "Any State", new GraphPosition(0f, 0f)),
                ..asset.states.Select(state => new AvaloniaStateGraphNode(
                    state.id,
                    state.name,
                    new GraphPosition(state.x, state.y),
                    state.id == asset.defaultState
                ))
            ],
            asset.transitions
                .Select(edge => new AvaloniaStateGraphEdge(edge.id, edge.from == Guid.Empty ? ANY_STATE : edge.from, edge.to))
                .ToArray()
        );
        m_graphHost = new Decorator { Child = graph.GetView<Control>() };
        if (first)
        {
            m_graphHost.Loaded += (
                _,
                _
            ) => graph.FrameAll();
        }

        m_stateInspector = new ContentControl();
        m_stateEdits = new InspectionEdits();
        RefreshStateInspector(publish: false);
        (Control transport, Control preview, Control options, Action advance) = StatePreview(asset, graph);
        m_advanceStatePreview = advance;
        PresentInspection(
            StateInspectionTarget(graph),
            canEdit ? m_stateEdits : null,
            transport,
            preview,
            options,
            m_stateInspector,
            InspectorSection("Parameters", Parameters(asset, canEdit, m_stateEdits))
        );
        return m_graphHost;
    }

    private void OnStateGraphContextRequested(
        object? sender,
        ContextRequestedEventArgs args
    ) {
        if (m_graph is not { } graph || m_asset is not { } asset || sender is not AvaloniaGraphCanvas canvas)
        {
            return;
        }
        bool pointer = args.TryGetPosition(canvas, out Point point);
        GraphPosition position = pointer ? canvas.ToGraph(point) : canvas.FindInsertionPosition();
        var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        menu.Items.Add(AnimationMenuItem("New State", () => AddState(blend: false), graph.canEdit));
        menu.Items.Add(AnimationMenuItem("New Blend Tree State", () => AddState(blend: true), graph.canEdit));
        menu.Items.Add(AnimationMenuItem("New Blend Tree", AddTree, graph.canEdit));
        if (asset.blendTrees.Length > 0)
        {
            var openTree = new MenuItem { Header = "Open Blend Tree" };
            foreach (AnimationBlendTree tree in asset.blendTrees)
            {
                openTree.Items.Add(AnimationMenuItem(tree.name, () => OpenBlendTree(tree.id)));
            }
            menu.Items.Add(openTree);
        }
        menu.Items.Add(ParameterMenu(asset, graph.canEdit));
        menu.Items.Add(new Separator());
        menu.Items.Add(AnimationMenuItem("Frame All", graph.FrameAll));
        args.Handled = true;
        menu.Open(canvas);

        void AddState(bool blend)
        {
            if (!ReferenceEquals(m_asset, asset) || mode != AnimationEditorMode.StateMachine || !graph.canEdit)
            {
                return;
            }
            AnimationBlendTree? tree = blend ? new AnimationBlendTree() : null;
            var state = new AnimationState
            {
                motionID = tree?.id ?? asset.motions.FirstOrDefault()?.id ?? Guid.Empty,
                x = position.x,
                y = position.y
            };
            state.name = tree?.name ?? state.name;
            QueueEdit(new AnimationEdit
            {
                states = [..asset.states, state],
                defaultState = asset.defaultState == Guid.Empty ? state.id : asset.defaultState,
                blendTrees = tree is null ? null : [..asset.blendTrees, tree]
            });
        }

        void AddTree()
        {
            var tree = new AnimationBlendTree();
            QueueEdit(new AnimationEdit { blendTrees = [..asset.blendTrees, tree] }, () => OpenBlendTree(tree.id));
        }
    }

    private AnimationInspectionTarget StateInspectionTarget(AvaloniaStateGraph graph)
        => new(m_document!.documentID, AnimationEditorMode.StateMachine, graph.selectedNodes.FirstOrDefault(), graph.selectedEdge);

    private void RefreshStateInspector(bool publish)
    {
        if (m_graph is not { } graph || m_asset is not { } asset || m_stateInspector is null || m_stateEdits is null)
        {
            return;
        }
        var edits = new InspectionEdits();
        m_stateEdits.selection = edits;
        Control? fields = StateSelectionFields(asset, StateInspectionTarget(graph), edits);
        m_stateInspector.Content = fields;
        m_stateInspector.IsVisible = fields is not null;
        m_stateInspector.IsEnabled = graph.canEdit;
        if (publish)
        {
            m_commands.Enqueue(() =>
            {
                if (mode == AnimationEditorMode.StateMachine && ReferenceEquals(m_graph, graph))
                {
                    SetInspection(StateInspectionTarget(graph), inspectionContent, true);
                }
            });
        }
    }

    private Control? StateSelectionFields(
        AnimationAsset asset,
        AnimationInspectionTarget target,
        InspectionEdits edits
    ) {
        if (asset.TryGetState(target.item, out AnimationState state))
        {
            return InspectorSection("Properties", StateFields(asset, state, edits));
        }
        AnimationTransition transition = asset.transitions.FirstOrDefault(edge => edge.id == target.edge);
        return transition.id == Guid.Empty ? null : InspectorSection("Properties", TransitionFields(asset, transition, edits));
    }

    private Control StateFields(
        AnimationAsset asset,
        AnimationState state,
        InspectionEdits edits
    ) {
        var name = new TextBox { Text = state.name };
        NumericUpDown speed = NumberField(state.speed);
        speed.Minimum = 0;
        ComboBox motion = Picker(
            new[] { new Choice<Guid>(Guid.Empty, "None") }
                .Concat(asset.motions.Select(item => new Choice<Guid>(item.id, item.name)))
                .Concat(asset.blendTrees.Select(item => new Choice<Guid>(item.id, item.name))),
            state.motionID
        );
        edits.fields.Add(edit =>
        {
            AnimationState changed = state;
            changed.name = NameOr(name, state.name);
            changed.motionID = (motion.SelectedItem as Choice<Guid>)?.id ?? Guid.Empty;
            changed.speed = NumberOr(speed, state.speed);
            if (changed.name != state.name || changed.motionID != state.motionID || changed.speed != state.speed)
            {
                edit.states = asset.states.Select(item => item.id == changed.id ? changed : item).ToArray();
            }
        });
        return Column(
            Field("Name", name),
            Field("Motion", motion),
            Field("Speed", speed),
            Row(
                Button("Set Default", () => QueueEdit(new AnimationEdit { defaultState = state.id })),
                Button("Delete State", () =>
                {
                    AnimationState[] remaining = asset.states.Where(item => item.id != state.id).ToArray();
                    QueueEdit(new AnimationEdit
                    {
                        states = remaining,
                        defaultState = state.id == asset.defaultState ? remaining.FirstOrDefault().id : asset.defaultState,
                        transitions = asset.transitions.Where(edge => edge.from != state.id && edge.to != state.id).ToArray()
                    });
                })
            )
        );
    }

    private Control TransitionFields(
        AnimationAsset asset,
        AnimationTransition transition,
        InspectionEdits edits
    ) {
        var useExitTime = new CheckBox { IsChecked = transition.hasExitTime };
        NumericUpDown exitTime = NumberField(transition.exitTime);
        exitTime.Minimum = 0;
        NumericUpDown duration = NumberField(transition.durationSeconds);
        duration.Minimum = 0;
        StackPanel conditions = Column();
        List<(Guid parameter, ComboBox control)> choices = [];
        foreach (AnimationParameter param in asset.parameters.Where(static parameter => !parameter.isFloat))
        {
            AnimationCondition existing = transition.conditions.FirstOrDefault(condition => condition.parameterID == param.id);
            int value = existing.parameterID == Guid.Empty ? 0 : existing.value ? 1 : 2;
            ComboBox control = Picker(
                new Choice<int>[] { new Choice<int>(0, "Ignore"), new Choice<int>(1, "True"), new Choice<int>(2, "False") },
                value
            );
            choices.Add((param.id, control));
            conditions.Children.Add(Field(param.name, control));
        }
        string from = asset.TryGetState(transition.from, out AnimationState source) ? source.name : "Any State";
        string to = asset.TryGetState(transition.to, out AnimationState target) ? target.name : string.Empty;
        edits.fields.Add(edit =>
        {
            AnimationTransition changed = transition;
            changed.hasExitTime = useExitTime.IsChecked == true;
            changed.exitTime = NumberOr(exitTime, transition.exitTime);
            changed.durationSeconds = NumberOr(duration, transition.durationSeconds);
            changed.conditions = choices.Where(static choice => choice.control.SelectedIndex > 0)
                .Select(static choice => new AnimationCondition
                {
                    parameterID = choice.parameter,
                    value = choice.control.SelectedIndex == 1
                })
                .ToArray();
            if (changed.hasExitTime != transition.hasExitTime || changed.exitTime != transition.exitTime
                || changed.durationSeconds != transition.durationSeconds || !changed.conditions.SequenceEqual(transition.conditions)
            ) {
                edit.transitions = asset.transitions.Select(item => item.id == changed.id ? changed : item).ToArray();
            }
        });
        return Column(
            new TextBlock { Text = $"{from} → {to}" },
            Field("Has Exit Time", useExitTime),
            Field("Normalized Exit Time", exitTime),
            Field("Duration (seconds)", duration),
            conditions,
            Row(
                Button("Delete Transition", () => QueueEdit(
                    new AnimationEdit { transitions = asset.transitions.Where(item => item.id != transition.id).ToArray() }
                ))
            )
        );
    }

    private Control Parameters(
        AnimationAsset asset,
        bool canEdit,
        InspectionEdits edits
    ) {
        StackPanel list = Column();
        for (int index = 0; index < asset.parameters.Length; index++)
        {
            int row = index;
            AnimationParameter parameter = asset.parameters[row];
            var name = new TextBox { Text = parameter.name, MinWidth = 110 };
            NumericUpDown number = NumberField(parameter.defaultFloat);
            var toggle = new CheckBox { IsChecked = parameter.defaultBool };
            edits.fields.Add(edit =>
            {
                AnimationParameter changed = parameter;
                changed.name = NameOr(name, parameter.name);
                changed.defaultBool = toggle.IsChecked == true;
                changed.defaultFloat = NumberOr(number, parameter.defaultFloat);
                if (changed.name != parameter.name || changed.defaultBool != parameter.defaultBool
                    || changed.defaultFloat != parameter.defaultFloat
                ) {
                    edit.parameters ??= asset.parameters.ToArray();
                    edit.parameters[row] = changed;
                }
            });
            list.Children.Add(
                Field(
                    parameter.isFloat ? "Float" : "Bool",
                    Row(
                        name,
                        parameter.isFloat ? number : toggle,
                        Button("Delete", () => QueueEdit(new AnimationEdit
                        {
                            parameters = asset.parameters.Where(item => item.id != parameter.id).ToArray(),
                            blendTrees = asset.blendTrees.Select(tree => (
                                tree.parameterID == parameter.id
                                ? new AnimationBlendTree { id = tree.id, name = tree.name }
                                : tree
                            )).ToArray(),
                            transitions = asset.transitions.Select(transition =>
                            {
                                transition.conditions = transition.conditions
                                    .Where(condition => condition.parameterID != parameter.id)
                                    .ToArray();
                                return transition;
                            }).ToArray()
                        }))
                    )
                )
            );
        }
        list.IsEnabled = canEdit;
        return list;
    }

    private MenuItem ParameterMenu(
        AnimationAsset asset,
        bool canEdit
    ) {
        var menu = new MenuItem { Header = "Add Parameter", IsEnabled = canEdit };
        menu.Items.Add(AnimationMenuItem("Bool", () => AddParameter("Bool", false)));
        menu.Items.Add(AnimationMenuItem("Float", () => AddParameter("Float", true)));
        return menu;

        void AddParameter(
            string name,
            bool isFloat
        ) => QueueEdit(new AnimationEdit { parameters = [..asset.parameters, new AnimationParameter { name = name, isFloat = isFloat }] });
    }

    private (Control transport, Control preview, Control options, Action advance) StatePreview(
        AnimationAsset asset,
        AvaloniaStateGraph? graph,
        bool pinned = false
    ) {
        var initial = new AnimationControllerPlayback(asset);
        AnimationControllerPlayback playback = initial;
        long timestamp = 0;
        IAnimationControllerPlayer? player = null;
        bool simulating = false;
        Button transport = PlaybackToggle(
            () => timestamp != 0,
            () =>
            {
                playback = new AnimationControllerPlayback(asset);
                timestamp = Stopwatch.GetTimestamp();
            },
            () =>
            {
                playback = new AnimationControllerPlayback(asset);
                timestamp = 0;
            }
        );
        StackPanel controls = Column();
        foreach (AnimationParameter parameter in asset.parameters)
        {
            if (parameter.isFloat)
            {
                NumericUpDown value = NumberField(parameter.defaultFloat);
                value.ValueChanged += (
                    _,
                    _
                ) => playback.SetFloat(parameter.id, (float)(value.Value ?? 0m));
                controls.Children.Add(Field(parameter.name, value));
            }
            else
            {
                var value = new CheckBox { IsChecked = parameter.defaultBool };
                value.IsCheckedChanged += (
                    _,
                    _
                ) => playback.SetBool(parameter.id, value.IsChecked == true);
                controls.Children.Add(Field(parameter.name, value));
            }
        }
        var status = new TextBlock { IsVisible = false, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
        controls.Children.Add(status);
        Control preview = PreviewMessage("No visual tracks to preview");
        if (m_document is { } document && m_documents is { } documents
        ) {
            AnimationTrackEditor[] editors = documents.trackEditors.Where(editor => asset.motions.Any(
                motion => motion.extensionTracks.Any(track => track.bindingId == editor.bindingID)
            )).ToArray();
            if (editors.Length > 0)
            {
                preview = HostTrackContent(content =>
                {
                    _ = Inno.Assets.Assets.TryLoad(document.assetID, out AnimationAsset? canonical);
                    foreach (AnimationTrackEditor editor in editors)
                    {
                        editor.BuildPreview(
                            content,
                            canonical,
                            () =>
                            {
                                if (simulating)
                                {
                                    return player?.TrySampleExtension(editor.bindingID, out AnimationExtensionKey? liveKey) == true
                                           ? liveKey
                                           : null;
                                }
                                return playback.TrySampleExtension(editor.bindingID, out AnimationExtensionKey? key)
                                       ? key
                                       : null;
                            }
                        );
                    }
                }, pinned);
            }
        }
        return (transport, preview, controls, Advance);

        void Advance()
        {
            simulating = IsSimulating();
            transport.IsEnabled = controls.IsEnabled = !simulating;
            AnimationControllerStatus current = default;
            if (simulating)
            {
                timestamp = 0;
                player = m_document is { } document ? AnimationDocuments.FindSelectedPlayer(m_context, document.assetID) : null;
                current = player?.playbackStatus ?? default;
            }
            else if (timestamp != 0)
            {
                long now = Stopwatch.GetTimestamp();
                playback.Advance(Stopwatch.GetElapsedTime(timestamp, now).TotalSeconds);
                timestamp = now;
                current = playback.status;
            }
            status.IsVisible = simulating;
            status.Text = player is null ? "Select an Animator using this asset" : "Tracking selected Animator";
            UpdatePlaybackToggle(transport, timestamp != 0);
            graph?.SetPlayback(current.state, current.destinationState, current.transition, current.transitionProgress);
        }
    }

    private bool IsSimulating() => m_context.modules.TryGet(out IEditorPlayMode? mode) && mode.isPlaying;

    private void AddTransition(
        Guid from,
        Guid to
    ) {
        if (m_asset is not { } asset || to == ANY_STATE)
        {
            return;
        }
        QueueEdit(new AnimationEdit
        {
            transitions = [..asset.transitions, new AnimationTransition { from = from == ANY_STATE ? Guid.Empty : from, to = to }]
        });
    }

    private bool MoveStates(IReadOnlyDictionary<Guid, GraphPosition> moved)
    {
        if (m_asset is not { } asset || moved.ContainsKey(ANY_STATE))
        {
            return false;
        }
        AnimationState[] states = asset.states.Select(state =>
        {
            if (moved.TryGetValue(state.id, out GraphPosition position))
            {
                state.x = position.x;
                state.y = position.y;
            }
            return state;
        }).ToArray();
        QueueEdit(new AnimationEdit { states = states });
        return true;
    }

    private void OpenStateMotion(Guid stateID)
    {
        if (m_asset?.TryGetState(stateID, out AnimationState state) != true || state.motionID == Guid.Empty)
        {
            return;
        }
        if (m_asset.FindBlendTree(state.motionID) is not null)
        {
            OpenBlendTree(state.motionID, stateID);
        }
        else
        {
            OpenClip(state.motionID);
        }
    }

    private void OpenClip(
        Guid motion,
        Guid parentTree = default
    ) {
        m_clipParentTree = parentTree;
        m_clipID = motion;
        m_playhead = 0;
        m_selectedKey = Guid.Empty;
        m_playing = false;
        m_views.SelectedIndex = (int)AnimationEditorMode.Timeline;
        InspectViewOnRefresh();
    }

    private static MenuItem AnimationMenuItem(
        string title,
        Action invoke,
        bool enabled = true
    ) {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        item.Click += (
            _,
            _
        ) => invoke();
        return item;
    }

    private static NumericUpDown NumberField(float value)
        => new()
    {
        Value = FieldValue(value),
        Increment = 0.1m,
        MinWidth = 80
    };

    private static string NameOr(
        TextBox field,
        string current
    ) => field.Text != current && field.Text?.Trim() is { Length: > 0 } name ? name : current;

    private static decimal FieldValue(float value) => (decimal)Math.Clamp((double)value, -1e27, 1e27);

    private static float NumberOr(
        NumericUpDown editor,
        float current
    ) => editor.Value is { } value && value != FieldValue(current) ? (float)value : current;
}
