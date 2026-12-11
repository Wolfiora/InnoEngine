using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Inno.Animation;
using Inno.Core.Graphs;
using Inno.Editor.Animation;

using DockEdge = Avalonia.Controls.Dock;

namespace Inno.Editor.Avalonia;

internal sealed partial class AnimationWorkspace
{
    private static readonly GraphNodeID BLEND_ROOT = new("blend");
    private static readonly GraphPortID BLEND_INPUT = new("blend");
    private AvaloniaGraphCanvas? m_blendGraph;
    private Decorator? m_blendGraphHost;
    private BlendTreePreview? m_blendPreview;
    private Guid m_treeID;
    private Guid m_treeState;
    private Guid m_framedTree;
    private Action? m_blendSelection;

    private Control BlendTrees(
        AnimationAsset asset,
        AnimationAsset? previous,
        bool canEdit
    ) {
        AnimationBlendTree? tree = asset.FindBlendTree(m_treeID) ?? asset.blendTrees.FirstOrDefault();
        m_treeID = tree?.id ?? Guid.Empty;
        ComboBox trees = Picker(asset.blendTrees.Select(item => new Choice<Guid>(item.id, item.name)), m_treeID);
        AutomationProperties.SetName(trees, "Blend Tree");
        trees.SelectionChanged += (
            _,
            _
        ) =>
        {
            if (trees.SelectedItem is Choice<Guid> selected)
            {
                m_treeID = selected.id;
                m_treeState = Guid.Empty;
                m_inspectOnRefresh = true;
                m_refresh = true;
            }
        };
        Button add = Button("New Blend Tree", () =>
        {
            var added = new AnimationBlendTree();
            m_treeID = added.id;
            m_treeState = Guid.Empty;
            m_inspectOnRefresh = true;
            QueueEdit(new AnimationEdit { blendTrees = [..asset.blendTrees, added] });
        });
        add.IsEnabled = canEdit;
        WrapPanel toolbar = Row(Button("‹ State Machine", () => m_views.SelectedIndex = (int)AnimationEditorMode.StateMachine));
        if (asset.TryGetState(m_treeState, out AnimationState state) && state.motionID == m_treeID)
        {
            toolbar.Children.Add(
                new TextBlock { Text = state.name, Classes = { "secondary" }, VerticalAlignment = VerticalAlignment.Center }
            );
        }
        toolbar.Children.Add(trees);
        toolbar.Children.Add(add);
        toolbar.Margin = INSET;
        SetDock(toolbar, DockEdge.Top);
        var edits = new InspectionEdits();
        Control parameters = InspectorSection("Parameters", Parameters(asset, canEdit, edits));
        if (tree is null)
        {
            ResetBlendView();
            PresentInspection(
                new AnimationInspectionTarget(m_document!.documentID, mode, Guid.Empty),
                canEdit ? edits : null,
                null,
                null,
                null,
                parameters
            );
            var empty = new TextBlock
            {
                Text = "Create a Blend Tree or open one from a state.",
                Classes = { "secondary" },
                Margin = INSET
            };
            return new DockPanel { Children = { toolbar, empty } };
        }

        m_blendGraphHost?.Child = null;
        bool frame = m_blendGraph is null || m_framedTree != tree.id;
        if (frame)
        {
            ResetBlendView();
            m_blendGraph = new AvaloniaGraphCanvas();
            m_framedTree = tree.id;
        }
        AvaloniaGraphCanvas graph = m_blendGraph!;
        var preview = new BlendTreePreview(asset, tree, state.motionID == tree.id ? state.speed : 1f);
        m_blendPreview = preview;
        AnimationBlendChild[] children = tree.children;
        GraphNodeID[] leaves = children.Select(child => BlendLeaf(child.threshold)).ToArray();
        string[] names = children.Select(child => (
            asset.TryGetMotion(child.motionID, out AnimationMotion? motion)
            ? motion.name
            : "Missing Clip"
        )).ToArray();
        GraphEdgeID[] branches = leaves.Select(leaf => new GraphEdgeID(leaf.value)).ToArray();
        var outputs = new AvaloniaGraphCanvas.Port[children.Length];
        var nodes = new AvaloniaGraphCanvas.Node[children.Length + 1];
        var edges = new GraphEdgeRecord[children.Length];
        const float ROW_HEIGHT = 58;
        for (int i = 0; i < children.Length; i++)
        {
            var output = new GraphEndpoint(BLEND_ROOT, new GraphPortID(leaves[i].value));
            var input = new GraphEndpoint(leaves[i], BLEND_INPUT);
            outputs[i] = new AvaloniaGraphCanvas.Port(output, GraphPortDirection.Output, names[i], "Motion", "EditorGraphVectorBrush");
            nodes[i + 1] = new AvaloniaGraphCanvas.Node(
                new GraphNodeRecord(leaves[i], "clip") { position = new GraphPosition(390f, i * ROW_HEIGHT) },
                names[i],
                [new AvaloniaGraphCanvas.Port(input, GraphPortDirection.Input, "Blend Tree", "Motion", "EditorGraphVectorBrush")],
                null,
                compact: true
            );
            edges[i] = new GraphEdgeRecord(branches[i], output, input);
        }
        AnimationParameter parameter = asset.parameters.FirstOrDefault(item => item.id == tree.parameterID && item.isFloat);
        Control? parameterControl = BlendParameterControl(
            parameter,
            children,
            preview,
            () => graph.SetEdgeWeights(preview.Weights(branches))
        );
        if (parameterControl is null)
        {
            graph.SetEdgeWeights(null);
        }
        nodes[0] = new AvaloniaGraphCanvas.Node(
            new GraphNodeRecord(BLEND_ROOT, "blend-tree")
            {
                position = new GraphPosition(
                    72f,
                    (float)((children.Length - 1) * (ROW_HEIGHT - AvaloniaGraphCanvas.COMPACT_PORT_HEIGHT) / 2)
                )
            },
            tree.name,
            outputs,
            parameterControl,
            compact: true
        );
        graph.selectionChanged -= m_blendSelection;
        PresentBlendGraph(graph, nodes, edges, frame, previous?.FindBlendTree(tree.id), tree);
        m_blendGraphHost = new Decorator { Child = graph };

        Button addMotion = Button("Add Motion", () =>
        {
            float last = children.Length == 0 ? -1f : children[^1].threshold;
            float threshold = Math.Max(last + 1, MathF.BitIncrement(last));
            if (!float.IsFinite(threshold))
            {
                ShowDiagnostic("Choose a smaller final threshold before adding a motion.");
                return;
            }
            ReplaceBlendTree(
                asset,
                tree,
                tree.name,
                tree.parameterID,
                [..children, new AnimationBlendChild { motionID = asset.motions[0].id, threshold = threshold }]
            );
        });
        addMotion.IsEnabled = canEdit && parameter.id != Guid.Empty && asset.motions.Length > 0;
        if (!addMotion.IsEnabled && canEdit)
        {
            ToolTip.SetTip(addMotion, "Choose a Float parameter in Inspector and add at least one Clip.");
            ToolTip.SetShowOnDisabled(addMotion, true);
        }
        toolbar.Children.Add(addMotion);
        toolbar.Children.Add(Button("Frame All", graph.FrameAll));

        var fields = new ContentControl();
        int SelectedChild()
            => graph.selectedNodes.Count == 1
               ? Array.IndexOf(leaves, graph.selectedNodes.First())
               : graph.selectedEdge is { } edge ? Array.IndexOf(branches, edge) : -1;

        void UpdateSelection(bool publish)
        {
            int selected = SelectedChild();
            var selection = new InspectionEdits();
            edits.selection = selection;
            fields.Content = selected >= 0
                             ? InspectorSection("Motion", BlendChildFields(asset, tree, selected, canEdit, selection))
                             : InspectorSection("Blend Tree", BlendTreeFields(asset, tree, canEdit, selection));
            if (publish)
            {
                SetInspection(Target(selected), inspectionContent, true);
            }
        }
        AnimationInspectionTarget Target(int index)
            => new(m_document!.documentID, mode, tree.id, track: index < 0 ? null : leaves[index].value);

        m_blendSelection = () =>
        {
            m_commands.Enqueue(() =>
            {
                if (mode == AnimationEditorMode.BlendTree && ReferenceEquals(preview, m_blendPreview))
                {
                    UpdateSelection(publish: true);
                }
            });
        };
        graph.selectionChanged += m_blendSelection;
        graph.openNode = node =>
        {
            int index = Array.IndexOf(leaves, node);
            if (index < 0)
            {
                return false;
            }
            if (!asset.TryGetMotion(children[index].motionID, out _))
            {
                return false;
            }
            OpenClip(children[index].motionID, tree.id);
            return true;
        };
        UpdateSelection(publish: false);
        Control transport = PlaybackToggle(() => preview.isPlaying, preview.Play, preview.Stop);
        PresentInspection(
            Target(SelectedChild()),
            canEdit ? edits : null,
            transport,
            BlendPreviewSurface(asset, tree, preview),
            null,
            fields,
            parameters
        );
        return new DockPanel { Children = { toolbar, m_blendGraphHost } };
    }

    private void ResetBlendView()
    {
        if (m_blendGraph is { } graph)
        {
            graph.selectionChanged -= m_blendSelection;
            graph.openNode = null;
        }
        if (m_blendGraphHost is { } host)
        {
            host.Child = null;
        }
        m_blendSelection = null;
        m_blendGraphHost = null;
        m_blendGraph = null;
        m_blendPreview = null;
    }

    private Control BlendTreeFields(
        AnimationAsset asset,
        AnimationBlendTree tree,
        bool canEdit,
        InspectionEdits edits
    ) {
        var name = new TextBox { Text = tree.name };
        ComboBox parameter = Picker(
            new[] { new Choice<Guid>(Guid.Empty, "None") }
                .Concat(asset.parameters.Where(static item => item.isFloat).Select(item => new Choice<Guid>(item.id, item.name))),
            tree.parameterID
        );
        edits.fields.Add(edit =>
        {
            string treeName = NameOr(name, tree.name);
            Guid parameterID = (parameter.SelectedItem as Choice<Guid>)?.id ?? Guid.Empty;
            if (treeName != tree.name || parameterID != tree.parameterID)
            {
                edit.blendTrees = WithBlendTree(asset, tree, treeName, parameterID, tree.children);
            }
        });
        StackPanel fields = Column(
            Field("Name", name),
            Field("Float Parameter", parameter),
            Button("Delete Blend Tree", () => DeleteBlendTree(asset, tree))
        );
        fields.IsEnabled = canEdit;
        return fields;
    }

    private Control BlendChildFields(
        AnimationAsset asset,
        AnimationBlendTree tree,
        int index,
        bool canEdit,
        InspectionEdits edits
    ) {
        AnimationBlendChild child = tree.children[index];
        ComboBox motion = Picker(asset.motions.Select(item => new Choice<Guid>(item.id, item.name)), child.motionID);
        NumericUpDown threshold = NumberField(child.threshold);
        edits.fields.Add(edit =>
        {
            Guid motionID = (motion.SelectedItem as Choice<Guid>)?.id ?? child.motionID;
            float value = NumberOr(threshold, child.threshold);
            if (motionID == child.motionID && value == child.threshold)
            {
                return;
            }
            AnimationBlendChild[] children = tree.children.ToArray();
            children[index] = new AnimationBlendChild { motionID = motionID, threshold = value };
            edit.blendTrees = WithBlendTree(asset, tree, tree.name, tree.parameterID, children);
        });
        StackPanel fields = Column(
            Field("Clip", motion),
            Field("Threshold", threshold),
            Button("Remove Motion", () => ReplaceBlendTree(
                asset,
                tree,
                tree.name,
                tree.parameterID,
                tree.children.Where((
                    _,
                    row
                ) => row != index).ToArray()
            ))
        );
        fields.IsEnabled = canEdit;
        return fields;
    }

    private void ReplaceBlendTree(
        AnimationAsset asset,
        AnimationBlendTree tree,
        string name,
        Guid parameter,
        AnimationBlendChild[] children
    ) => QueueEdit(new AnimationEdit { blendTrees = WithBlendTree(asset, tree, name, parameter, children) });

    private void DeleteBlendTree(
        AnimationAsset asset,
        AnimationBlendTree tree
    ) => QueueEdit(new AnimationEdit
    {
        states = asset.states.Select(state =>
        {
            if (state.motionID == tree.id)
            {
                state.motionID = Guid.Empty;
            }
            return state;
        }).ToArray(),
        blendTrees = asset.blendTrees.Where(item => item.id != tree.id).ToArray()
    });

    private Control BlendPreviewSurface(
        AnimationAsset asset,
        AnimationBlendTree tree,
        BlendTreePreview preview,
        bool pinned = false
    ) {
        if (m_document is not { } document || m_documents is not { } documents)
        {
            return PreviewMessage("No visual tracks to preview");
        }
        HashSet<Guid> clips = tree.children.Select(static child => child.motionID).ToHashSet();
        HashSet<string> bindings = asset.motions.Where(motion => clips.Contains(motion.id))
            .SelectMany(static motion => motion.extensionTracks.Select(static track => track.bindingId))
            .ToHashSet();
        AnimationTrackEditor[] editors = documents.trackEditors.Where(editor => bindings.Contains(editor.bindingID)).ToArray();
        if (editors.Length == 0)
        {
            return PreviewMessage("No visual tracks to preview");
        }
        return HostTrackContent(content =>
        {
            _ = Inno.Assets.Assets.TryLoad(document.assetID, out AnimationAsset? canonical);
            foreach (AnimationTrackEditor editor in editors)
            {
                editor.BuildPreview(content, canonical, () => preview.Sample(editor.bindingID));
            }
        }, pinned);
    }

    private static void PresentBlendGraph(
        AvaloniaGraphCanvas graph,
        AvaloniaGraphCanvas.Node[] nodes,
        GraphEdgeRecord[] edges,
        bool frame,
        AnimationBlendTree? previous,
        AnimationBlendTree tree
    ) {
        (GraphNodeID before, GraphNodeID after)? change = frame ? null : ChangedBlendChild(previous, tree);
        GraphEdgeID? selectedEdge = graph.selectedEdge;
        GraphNodeID[]? selection = change is { } child && graph.selectedNodes.Contains(child.before)
                                   ? graph.selectedNodes.Select(id => id == child.before ? child.after : id).ToArray()
                                   : null;
        graph.Present(nodes, edges, []);
        if (frame)
        {
            graph.SelectNodes([BLEND_ROOT]);
        }
        else if (selection is not null)
        {
            graph.SelectNodes(selection);
        }
        else if (change is { } branch && selectedEdge is { } edge && edge.value == branch.before.value)
        {
            graph.SelectEdge(new GraphEdgeID(branch.after.value));
        }
    }

    private static (GraphNodeID before, GraphNodeID after)? ChangedBlendChild(
        AnimationBlendTree? previous,
        AnimationBlendTree? tree
    ) {
        // Match a single changed row regardless of its sorted position. The draft delta also covers Undo and Redo.
        if (previous is null || tree is null || previous.children.Length != tree.children.Length
            || previous.children.Except(tree.children).ToArray() is not [var removed]
            || tree.children.Except(previous.children).ToArray() is not [var added]
        ) {
            return null;
        }
        GraphNodeID before = BlendLeaf(removed.threshold);
        GraphNodeID after = BlendLeaf(added.threshold);
        return before == after ? null : (before, after);
    }

    private static GraphNodeID BlendLeaf(float threshold) => new(threshold.ToString("R", CultureInfo.InvariantCulture));

    private static Control? BlendParameterControl(
        AnimationParameter parameter,
        AnimationBlendChild[] children,
        BlendTreePreview preview,
        Action? changed
    ) {
        if (parameter.id == Guid.Empty || children.Length == 0)
        {
            return null;
        }
        double minimum = children[0].threshold;
        double maximum = children[^1].threshold;
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = Math.Clamp(parameter.defaultFloat, minimum, maximum),
            IsEnabled = maximum > minimum
        };
        AutomationProperties.SetName(slider, $"Preview {parameter.name}");
        var value = new TextBlock { Classes = { "secondary" }, VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock
        {
            Text = parameter.name,
            Classes = { "secondary" },
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 74,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        void Update()
        {
            value.Text = $"{slider.Value:0.##}";
            preview.SetValue((float)slider.Value);
            changed?.Invoke();
        }
        slider.PropertyChanged += (
            _,
            change
        ) =>
        {
            if (change.Property == RangeBase.ValueProperty)
            {
                Update();
            }
        };
        Update();
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(slider, 1);
        Grid.SetColumn(value, 2);
        row.Children.Add(label);
        row.Children.Add(slider);
        row.Children.Add(value);
        return row;
    }

    private static AnimationBlendTree[] WithBlendTree(
        AnimationAsset asset,
        AnimationBlendTree tree,
        string name,
        Guid parameter,
        AnimationBlendChild[] children
    ) {
        var changed = new AnimationBlendTree
        {
            id = tree.id,
            name = name,
            parameterID = parameter,
            children = children.OrderBy(static child => child.threshold).ToArray()
        };
        return asset.blendTrees.Select(item => item.id == tree.id ? changed : item).ToArray();
    }

    private sealed class BlendTreePreview
    {
        private readonly AnimationAsset m_previewAsset;
        private readonly AnimationBlendTree m_tree;
        private AnimationControllerPlayback m_playback;
        private float m_value;
        private long m_timestamp;

        internal BlendTreePreview(
            AnimationAsset asset,
            AnimationBlendTree tree,
            float speed
        ) {
            m_tree = tree;
            var state = new AnimationState { motionID = tree.id, speed = speed };
            m_previewAsset = new AnimationAsset
            {
                states = [state],
                defaultState = state.id,
                parameters = asset.parameters,
                motions = asset.motions,
                blendTrees = [tree]
            };
            m_playback = new AnimationControllerPlayback(m_previewAsset);
        }

        internal bool isPlaying => m_timestamp != 0;

        internal AnimationExtensionKey? Sample(string binding)
            => m_playback.TrySampleExtension(binding, out AnimationExtensionKey? key) ? key : null;

        internal void Play() => m_timestamp = Stopwatch.GetTimestamp();

        internal void Stop()
        {
            m_timestamp = 0;
            m_playback = new AnimationControllerPlayback(m_previewAsset);
            _ = m_playback.SetFloat(m_tree.parameterID, m_value);
        }

        internal void Advance()
        {
            if (m_timestamp != 0)
            {
                long now = Stopwatch.GetTimestamp();
                m_playback.Advance(Stopwatch.GetElapsedTime(m_timestamp, now).TotalSeconds);
                m_timestamp = now;
            }
        }

        internal void SetValue(float value)
        {
            m_value = value;
            _ = m_playback.SetFloat(m_tree.parameterID, value);
        }

        internal Dictionary<GraphEdgeID, float> Weights(GraphEdgeID[] branches)
        {
            AnimationBlendChild[] children = m_tree.children;
            var weights = new Dictionary<GraphEdgeID, float>();
            int upper = Array.FindIndex(children, child => child.threshold >= m_value);
            if (upper <= 0)
            {
                weights.Add(branches[upper == 0 ? 0 : branches.Length - 1], 1f);
            }
            else
            {
                double low = children[upper - 1].threshold;
                float weight = (float)((m_value - low) / (children[upper].threshold - low));
                weights.Add(branches[upper - 1], 1f - weight);
                weights.Add(branches[upper], weight);
            }
            return weights;
        }
    }
}
