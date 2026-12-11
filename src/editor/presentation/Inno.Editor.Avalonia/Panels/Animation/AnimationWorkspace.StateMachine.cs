using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Avalonia.Controls;
using Inno.Animation;
using Inno.Core.Graphs;
using Inno.Editor.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private static readonly Guid ANY_STATE = new("fffffffe-166d-48b1-b6e8-6844e4582672");
    private AvaloniaStateGraph? m_graph;
    private Decorator? m_graphHost;
    private ContentControl? m_stateInspector;
    private AnimationControllerPlayback? m_statePreview;
    private StackPanel? m_statePreviewControls;
    private TextBlock? m_statePlaybackLabel;
    private long m_statePreviewTimestamp;

    private Control StateMachine(
        AnimationAsset asset,
        bool canEdit
    ) {
        m_graphHost?.Child = null;
        m_statePreview = null;
        bool first = m_graph is null;
        if (m_graph is null)
        {
            m_graph = new AvaloniaStateGraph();
            m_graph.selectionChanged += RefreshStateInspector;
            m_graph.transitionRequested += AddTransition;
            m_graph.moveNodes = MoveStates;
            m_graph.nodeOpened += OpenStateMotion;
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

        Button add = Button("New State", () =>
        {
            var state = new AnimationState
            {
                motionID = asset.motions.FirstOrDefault()?.id ?? Guid.Empty,
                x = 235 + (asset.states.Length % 3) * 220,
                y = 115 + (asset.states.Length / 3) * 112
            };
            QueueEdit(new AnimationEdit
            {
                states = [..asset.states, state],
                defaultState = asset.defaultState == Guid.Empty ? state.id : asset.defaultState
            });
        });
        add.IsEnabled = canEdit;
        WrapPanel tools = Row(Menu("Graph", add, Button("Frame All", graph.FrameAll)));
        tools.Margin = INSET;
        SetDock(tools, DockEdge.Top);
        m_stateInspector = new ContentControl();
        RefreshStateInspector();
        StackPanel lower = Column(
            m_stateInspector,
            AvaloniaInspectorControls.CreateSection("Parameters", Parameters(asset, canEdit)),
            AvaloniaInspectorControls.CreateSection("Preview", StatePreview(asset))
        );
        return Split(new DockPanel { Children = { tools, m_graphHost } }, lower);
    }

    private void RefreshStateInspector()
    {
        if (m_graph is not { } graph || m_asset is not { } asset || m_stateInspector is null)
        {
            return;
        }
        Control? fields = null;
        Guid selectedState = graph.selectedNodes.FirstOrDefault();
        if (asset.TryGetState(selectedState, out AnimationState state))
        {
            fields = StateFields(asset, state);
        }
        else if (graph.selectedEdge != Guid.Empty)
        {
            AnimationTransition transition = asset.transitions.FirstOrDefault(edge => edge.id == graph.selectedEdge);
            if (transition.id != Guid.Empty)
            {
                fields = TransitionFields(asset, transition);
            }
        }
        m_stateInspector.Content = fields is null ? null : AvaloniaInspectorControls.CreateSection("Properties", fields);
        m_stateInspector.IsEnabled = graph.canEdit;
    }

    private Control StateFields(
        AnimationAsset asset,
        AnimationState state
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
        return Column(
            Field("Name", name),
            Field("Motion", motion),
            Field("Speed", speed),
            Row(
                Button("Apply", () =>
                {
                    AnimationState changed = state;
                    changed.name = NameOr(name, state.name);
                    changed.motionID = (motion.SelectedItem as Choice<Guid>)?.id ?? Guid.Empty;
                    changed.speed = (float)(speed.Value ?? 1m);
                    QueueEdit(new AnimationEdit { states = asset.states.Select(item => item.id == changed.id ? changed : item).ToArray() });
                }),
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
        AnimationTransition transition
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
        return Column(
            new TextBlock { Text = $"{from} → {to}" },
            Field("Has Exit Time", useExitTime),
            Field("Normalized Exit Time", exitTime),
            Field("Duration (seconds)", duration),
            conditions,
            Row(
                Button("Apply Transition", () =>
                {
                    AnimationTransition changed = transition;
                    changed.hasExitTime = useExitTime.IsChecked == true;
                    changed.exitTime = (float)(exitTime.Value ?? 1m);
                    changed.durationSeconds = (float)(duration.Value ?? 0m);
                    changed.conditions = choices.Where(static choice => choice.control.SelectedIndex > 0)
                        .Select(static choice => new AnimationCondition
                        {
                            parameterID = choice.parameter,
                            value = choice.control.SelectedIndex == 1
                        })
                        .ToArray();
                    QueueEdit(
                        new AnimationEdit
                        {
                            transitions = asset.transitions.Select(item => item.id == changed.id ? changed : item).ToArray()
                        }
                    );
                }),
                Button("Delete Transition", () => QueueEdit(
                    new AnimationEdit { transitions = asset.transitions.Where(item => item.id != transition.id).ToArray() }
                ))
            )
        );
    }

    private Control Parameters(
        AnimationAsset asset,
        bool canEdit
    ) {
        StackPanel list = Column();
        foreach (AnimationParameter parameter in asset.parameters)
        {
            var name = new TextBox { Text = parameter.name, MinWidth = 110 };
            NumericUpDown number = NumberField(parameter.defaultFloat);
            var toggle = new CheckBox { IsChecked = parameter.defaultBool };
            list.Children.Add(
                Field(
                    parameter.isFloat ? "Float" : "Bool",
                    Row(
                        name,
                        parameter.isFloat ? number : toggle,
                        Button("Apply", () =>
                        {
                            AnimationParameter changed = parameter;
                            changed.name = NameOr(name, parameter.name);
                            changed.defaultBool = toggle.IsChecked == true;
                            changed.defaultFloat = (float)(number.Value ?? 0m);
                            QueueEdit(new AnimationEdit
                            {
                                parameters = asset.parameters.Select(item => item.id == changed.id ? changed : item).ToArray()
                            });
                        }),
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
        list.Children.Add(
            Row(
                Button(
                    "Add Bool",
                    () => QueueEdit(new AnimationEdit { parameters = [..asset.parameters, new AnimationParameter { name = "Bool" }] })
                ),
                Button(
                    "Add Float",
                    () => QueueEdit(
                        new AnimationEdit { parameters = [..asset.parameters, new AnimationParameter { name = "Float", isFloat = true }] }
                    )
                )
            )
        );
        list.IsEnabled = canEdit;
        return list;
    }

    private Control StatePreview(AnimationAsset asset)
    {
        StackPanel controls = Column(
            Row(
                Button("Play", () =>
                {
                    m_statePreview = new AnimationControllerPlayback(asset);
                    m_statePreviewTimestamp = Stopwatch.GetTimestamp();
                }),
                Button("Stop", () =>
                {
                    m_statePreview = null;
                    m_graph?.SetPlayback(Guid.Empty, Guid.Empty, Guid.Empty, 0d);
                })
            )
        );
        m_statePreviewControls = controls;
        foreach (AnimationParameter parameter in asset.parameters)
        {
            if (parameter.isFloat)
            {
                NumericUpDown value = NumberField(parameter.defaultFloat);
                value.ValueChanged += (
                    _,
                    _
                ) => m_statePreview?.SetFloat(parameter.id, (float)(value.Value ?? 0m));
                controls.Children.Add(Field(parameter.name, value));
            }
            else
            {
                var value = new CheckBox { IsChecked = parameter.defaultBool };
                value.IsCheckedChanged += (
                    _,
                    _
                ) => m_statePreview?.SetBool(parameter.id, value.IsChecked == true);
                controls.Children.Add(Field(parameter.name, value));
            }
        }
        var status = new TextBlock { IsVisible = false };
        m_statePlaybackLabel = status;
        StackPanel preview = Column(controls, status);
        if (m_document is { } document && m_documents is { } documents
            && Inno.Assets.Assets.TryLoad(document.assetID, out AnimationAsset? canonical)
        ) {
            var initial = new AnimationControllerPlayback(asset);
            var content = new EditorPanelContent();
            foreach (AnimationTrackEditor editor in documents.trackEditors)
            {
                if (asset.motions.Any(motion => motion.extensionTracks.Any(track => track.bindingId == editor.bindingID)))
                {
                    editor.BuildPreview(
                        content,
                        canonical,
                        () =>
                        {
                            if (IsSimulating())
                            {
                                IAnimationControllerPlayer? player = AnimationDocuments.FindSelectedPlayer(m_context, document.assetID);
                                return player?.TrySampleExtension(editor.bindingID, out AnimationExtensionKey? liveKey) == true
                                       ? liveKey
                                       : null;
                            }
                            return (m_statePreview ?? initial).TrySampleExtension(editor.bindingID, out AnimationExtensionKey? key)
                                   ? key
                                   : null;
                        }
                    );
                }
            }
            preview.Children.Add(HostTrackContent(content));
        }
        return preview;
    }

    private void AdvanceStatePreview()
    {
        if (m_views.SelectedIndex != 1 || m_graph is not { } graph || m_document is not { } document)
        {
            m_statePreview = null;
            return;
        }

        bool playing = IsSimulating();
        if (m_statePreviewControls is { } controls)
        {
            controls.IsEnabled = !playing;
        }
        AnimationControllerStatus status = default;
        IAnimationControllerPlayer? player = null;
        if (playing)
        {
            m_statePreview = null;
            player = AnimationDocuments.FindSelectedPlayer(m_context, document.assetID);
            status = player?.playbackStatus ?? default;
        }
        else if (m_statePreview is { } playback)
        {
            long now = Stopwatch.GetTimestamp();
            playback.Advance(Stopwatch.GetElapsedTime(m_statePreviewTimestamp, now).TotalSeconds);
            m_statePreviewTimestamp = now;
            status = playback.status;
        }
        if (m_statePlaybackLabel is { } label)
        {
            label.IsVisible = playing;
            label.Text = player is null ? "Select an Animator using this asset" : "Tracking selected Animator";
        }
        graph.SetPlayback(status.state, status.destinationState, status.transition, status.transitionProgress);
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
            m_treeID = state.motionID;
            m_views.SelectedIndex = 2;
        }
        else
        {
            m_clipID = state.motionID;
            m_playhead = 0;
            m_selectedKey = Guid.Empty;
            m_views.SelectedIndex = 0;
        }
    }

    private static NumericUpDown NumberField(float value)
        => new()
    {
        Value = (decimal)Math.Clamp((double)value, -1e27, 1e27),
        Increment = 0.1m,
        MinWidth = 80
    };

    private static string NameOr(
        TextBox field,
        string current
    ) => field.Text?.Trim() is { Length: > 0 } name ? name : current;
}
