using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Core.Collections;
using Inno.Editor.Animation;
using Inno.Editor.Interactions;
using Inno.Editor.PlayMode;
using Inno.Editor.Scene;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private static readonly Guid ANY_STATE = new("fffffffe-166d-48b1-b6e8-6844e4582672");
    private AvaloniaStateGraph? m_graph;
    private Decorator? m_graphHost;
    private ContentControl? m_stateInspector;
    private Action? m_advanceStatePreview;
    private IDisposable? m_statePreview;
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
                    state.id == asset.defaultState,
                    state.color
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

        m_stateInspector = new ContentControl
        {
            Classes = { "document-inspector-host" },
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        m_stateEdits = new InspectionEdits();
        RefreshStateInspector(publish: false);
        var (transport, preview, status, parameters, advance, playback) = StatePreview(asset, graph);
        m_statePreview = playback;
        m_advanceStatePreview = advance;
        PresentInspection(
            StateInspectionTarget(graph),
            canEdit ? m_stateEdits : null,
            transport,
            preview,
            status,
            m_stateInspector
        );
        return new Grid { Children = { m_graphHost, CanvasToolbar(parameters!) } };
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
        Guid stateID = pointer
                       ? Guid.TryParse(canvas.FindNode(position)?.value, out Guid hit) ? hit : Guid.Empty
                       : graph.selectedNodes.FirstOrDefault();
        Guid transitionID = graph.selectedEdge;
        if (pointer && (stateID != Guid.Empty || !Guid.TryParse(canvas.FindEdge(position)?.value, out transitionID)))
        {
            transitionID = Guid.Empty;
        }
        if (transitionID != Guid.Empty)
        {
            menu.Items.Add(AnimationMenuItem("Delete Transition", DeleteTransition, graph.canEdit));
            menu.Items.Add(new Separator());
        }
        if (asset.TryGetState(stateID, out _))
        {
            menu.Items.Add(AnimationMenuItem("Set Default", SetDefault, graph.canEdit && stateID != asset.defaultState));
            menu.Items.Add(AnimationMenuItem("Delete State", DeleteState, graph.canEdit));
            menu.Items.Add(new Separator());
        }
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
        menu.Items.Add(new Separator());
        menu.Items.Add(AnimationMenuItem("Frame All", graph.FrameAll));
        args.Handled = true;
        menu.Open(canvas);

        void DeleteTransition()
        {
            if (ReferenceEquals(m_asset, asset) && mode == AnimationEditorMode.StateMachine && graph.canEdit)
            {
                QueueEdit(new AnimationEdit { transitions = asset.transitions.Where(item => item.id != transitionID).ToArray() });
            }
        }

        void SetDefault()
        {
            if (ReferenceEquals(m_asset, asset) && mode == AnimationEditorMode.StateMachine && graph.canEdit)
            {
                QueueEdit(new AnimationEdit { defaultState = stateID });
            }
        }

        void DeleteState()
        {
            if (!ReferenceEquals(m_asset, asset) || mode != AnimationEditorMode.StateMachine || !graph.canEdit)
            {
                return;
            }
            AnimationState[] remaining = asset.states.Where(item => item.id != stateID).ToArray();
            QueueEdit(new AnimationEdit
            {
                states = remaining,
                defaultState = stateID == asset.defaultState ? remaining.FirstOrDefault().id : asset.defaultState,
                transitions = asset.transitions.Where(edge => edge.from != stateID && edge.to != stateID).ToArray()
            });
        }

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
            return StateProperties(asset, state, edits);
        }
        AnimationTransition transition = asset.transitions.FirstOrDefault(edge => edge.id == target.edge);
        return transition.id == Guid.Empty
               ? null
               : TransitionProperties(asset, transition, edits);
    }

    private Control StateProperties(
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
        int appliedMotion = motion.SelectedIndex;
        decimal? appliedSpeed = speed.Value;
        uint? stagedColor = state.color;
        var swatch = new InspectorColorSurface(InspectorColorSurfaceKind.Preview) { Width = 17, Height = 15 };
        var colorLabel = new TextBlock();
        var flyout = new Flyout { FlyoutPresenterClasses = { "inspector-color-popup" } };
        var colorButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Content = Row(swatch, colorLabel),
            Flyout = flyout
        };
        AutomationProperties.SetName(colorButton, "State Color");
        RefreshColor();
        flyout.Opening += (
            _,
            _
        ) =>
        {
            flyout.Content = new InspectorColorPicker(AvaloniaGraphCanvas.NodeColor(state.id.ToString(), stagedColor), [], color =>
            {
                stagedColor = color.ToUInt32();
                RefreshColor();
            });
        };
        flyout.Closed += (
            _,
            _
        ) => flyout.Content = null;
        colorButton.DetachedFromVisualTree += (
            _,
            _
        ) => flyout.Hide();
        edits.fields.Add(edit =>
        {
            AnimationState changed = state;
            changed.name = NameOr(name, state.name);
            changed.motionID = (motion.SelectedItem as Choice<Guid>)?.id ?? Guid.Empty;
            changed.speed = NumberOr(speed, state.speed);
            changed.color = stagedColor;
            if (changed.name != state.name || changed.motionID != state.motionID || changed.speed != state.speed
                || changed.color != state.color
            ) {
                edit.states = asset.states.Select(item => item.id == changed.id ? changed : item).ToArray();
            }
        });
        MenuItem reset = AvaloniaInspectorControls.CreateSectionCommand("Reset", () =>
        {
            name.Text = state.name;
            motion.SelectedIndex = appliedMotion;
            speed.Value = appliedSpeed;
            stagedColor = state.color;
            RefreshColor();
        });
        ToolTip.SetTip(reset, "Restore the last applied State properties.");
        MenuItem automatic = AvaloniaInspectorControls.CreateSectionCommand("Use Automatic Color", () =>
        {
            stagedColor = null;
            RefreshColor();
        });
        return AvaloniaInspectorControls.CreateInspectorSection(
            "Properties",
            Column(Field("Name", name), Field("Motion", motion), Field("Speed", speed), Field("Color", colorButton)),
            menu: new MenuFlyout { Items = { reset, automatic } }
        );

        void RefreshColor()
        {
            Color color = AvaloniaGraphCanvas.NodeColor(state.id.ToString(), stagedColor);
            swatch.SetColor(color.ToHsv());
            colorLabel.Text = stagedColor is null ? "Auto" : InspectorColorPicker.Hex(color);
        }
    }

    private Control TransitionProperties(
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
        int[] appliedConditions = choices.Select(static choice => choice.control.SelectedIndex).ToArray();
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
        MenuItem reset = AvaloniaInspectorControls.CreateSectionCommand("Reset", () =>
        {
            useExitTime.IsChecked = transition.hasExitTime;
            exitTime.Value = FieldValue(transition.exitTime);
            duration.Value = FieldValue(transition.durationSeconds);
            for (int index = 0; index < choices.Count; index++)
            {
                choices[index].control.SelectedIndex = appliedConditions[index];
            }
        });
        return AvaloniaInspectorControls.CreateInspectorSection(
            "Properties",
            Column(
                ReadOnlyField("Transition Name", $"{from} -> {to}"),
                Field("Has Exit Time", useExitTime),
                Field("Normalized Exit Time", exitTime),
                Field("Duration (seconds)", duration),
                conditions
            ),
            menu: new MenuFlyout { Items = { reset } }
        );
    }

    private (Control transport, Control preview, Control status, Control? parameters, Action advance, IDisposable playback) StatePreview(
        AnimationAsset asset,
        AvaloniaStateGraph? graph,
        bool pinned = false
    ) {
        var playback = new AnimationPreviewPlayback(asset);
        var previewValues = new Dictionary<Guid, AnimationParameter>();
        Button? parameters = null;
        AnimationPlaybackView? sample = null;
        bool simulating = false;
        Button transport = AnimationPreviewControls.PlaybackToggle(
            () => playback.isPlaying,
            () =>
            {
                playback.Play();
                foreach (AnimationParameter parameter in previewValues.Values)
                {
                    playback.SetParameter(parameter);
                }
            },
            () =>
            {
                previewValues.Clear();
                if (parameters is not null)
                {
                    ((Flyout)parameters.Flyout!).Content = CreateParameterPreview();
                }
                playback.Stop();
            }
        );
        if (graph is not null)
        {
            parameters = new Button
            {
                Content = "Parameters",
                Flyout = new Flyout { Content = CreateParameterPreview(), Placement = PlacementMode.BottomEdgeAlignedLeft }
            };
        }
        var status = new TextBlock { IsVisible = false, Classes = { "secondary" }, TextWrapping = TextWrapping.Wrap };
        Control preview = TrackPreview(asset.motions, Sample, pinned);
        return (transport, preview, status, parameters, Advance, playback);

        AnimationExtensionSegment Sample(string binding)
        {
            if (simulating)
            {
                return sample?.Sample(binding) ?? default;
            }
            return playback.Sample(binding);
        }

        Control CreateParameterPreview()
            => AnimationParameterControls.CreatePreview(asset.parameters, parameter =>
            {
                previewValues[parameter.id] = parameter;
                playback.SetParameter(parameter);
            });

        void Advance()
        {
            simulating = IsSimulating();
            transport.IsEnabled = !simulating;
            if (parameters is not null)
            {
                parameters.IsEnabled = !simulating;
            }
            AnimationControllerStatus current = default;
            if (simulating)
            {
                if (playback.isPlaying)
                {
                    playback.Stop();
                }
                sample = null;
                if (m_document is { } document && m_documents is { } documents
                    && IsEffectivelyVisible && m_context.modules.TryGet(out SceneQueries? queries)
                ) {
                    m_playbackInterest ??= queries.TrackPropertyProjection();
                    sample = documents.FindSelectedPlayback(m_context, document.assetID, m_playbackInterest);
                }
                else
                {
                    ReleasePlaybackInterest();
                }
                current = sample?.status ?? default;
            }
            else
            {
                sample = null;
                ReleasePlaybackInterest();
                if (playback.isPlaying)
                {
                    playback.Advance();
                    current = playback.status;
                }
            }
            status.IsVisible = simulating;
            status.Text = sample is null
                          ? "Select an object with one active playback of this animation"
                          : "Tracking selected playback";
            AnimationPreviewControls.UpdatePlaybackToggle(transport, playback.isPlaying);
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
        m_binding = string.Empty;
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
