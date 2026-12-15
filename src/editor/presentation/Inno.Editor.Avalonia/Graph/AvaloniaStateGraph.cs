using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Inno.Core.Collections;

namespace Inno.Editor.Avalonia;

/// <summary>
/// Displays a state machine in the shared node editor. Callbacks describe edits; the caller owns its document and history.
/// </summary>
public sealed class AvaloniaStateGraph
{
    private static readonly GraphPortID INPUT = new("in");
    private static readonly GraphPortID OUTPUT = new("out");
    private readonly AvaloniaGraphCanvas m_canvas = new() { directedEdges = true };
    private readonly Inno.Core.Execution.CollectibleObservers<Action> m_selectionChangedObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action<Guid, Guid>> m_transitionRequestedObservers = new();
    private readonly Inno.Core.Execution.CollectibleObservers<Action<Guid>> m_nodeOpenedObservers = new();

    /// <summary>
    /// Creates a state graph control to use on the Avalonia UI thread.
    /// </summary>
    public AvaloniaStateGraph()
    {
        m_canvas.selectionChanged += () => m_selectionChangedObservers.snapshot?.Invoke();
        m_canvas.moveNodes = moved => (
            moveNodes?.Invoke(
                moved.ToDictionary(static node => Guid.Parse(node.Key.value), static node => node.Value)
            ) == true
        );
        m_canvas.canConnectPorts = (
            from,
            to
        ) => from.nodeID != to.nodeID;
        m_canvas.portsConnected += (
            from,
            to,
            _
        ) => m_transitionRequestedObservers.snapshot?.Invoke(Guid.Parse(from.nodeID.value), Guid.Parse(to.nodeID.value));
        m_canvas.openNode = node =>
        {
            if (m_nodeOpenedObservers.snapshot is not { } open)
            {
                return false;
            }
            open(Guid.Parse(node.value));
            return true;
        };
    }

    /// <summary>
    /// Gets or sets whether the canvas offers movement and connection gestures.
    /// </summary>
    public bool canEdit
    {
        get => m_canvas.canEdit;
        set => m_canvas.canEdit = value;
    }

    /// <summary>
    /// Gets the stable IDs of the selected nodes.
    /// </summary>
    public Guid[] selectedNodes => m_canvas.selectedNodes.Select(static node => Guid.Parse(node.value)).ToArray();

    /// <summary>
    /// Gets the selected edge ID, or an empty ID if no edge is selected.
    /// </summary>
    public Guid selectedEdge => m_canvas.selectedEdge is { } edge ? Guid.Parse(edge.value) : Guid.Empty;

    /// <summary>
    /// Accepts a completed node move with the affected IDs and their new graph-space positions.
    /// Return true to keep the drag preview until the next snapshot; return false to restore the displayed positions.
    /// </summary>
    public Func<IReadOnlyDictionary<Guid, GraphPosition>, bool>? moveNodes { get; set; }

    /// <summary>
    /// Occurs when the user changes the node or edge selection.
    /// </summary>
    public event Action? selectionChanged
    {
        add => m_selectionChangedObservers.Add(value);
        remove => m_selectionChangedObservers.Remove(value);
    }

    /// <summary>
    /// Occurs after a completed connection gesture. The arguments are the source and destination node IDs.
    /// </summary>
    public event Action<Guid, Guid>? transitionRequested
    {
        add => m_transitionRequestedObservers.Add(value);
        remove => m_transitionRequestedObservers.Remove(value);
    }

    /// <summary>
    /// Occurs when the user double-clicks a node.
    /// </summary>
    public event Action<Guid>? nodeOpened
    {
        add => m_nodeOpenedObservers.Add(value);
        remove => m_nodeOpenedObservers.Remove(value);
    }

    /// <summary>
    /// Gets the mountable canvas. Mount the returned control in only one parent at a time.
    /// </summary>
    /// <typeparam name="TView">
    /// A presentation view type assignable from the canvas, such as Avalonia's Control.
    /// </typeparam>
    /// <returns>
    /// The same canvas for this graph's lifetime.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The requested type does not match the canvas.
    /// </exception>
    public TView GetView<TView>()
        where TView : class
            => m_canvas as TView ?? throw new InvalidOperationException("The requested view type is not supported by this graph.");

    /// <summary>
    /// Presents a state machine snapshot without changing the viewport or surviving selections.
    /// </summary>
    /// <param name="nodes">
    /// Nodes and their graph-space positions, with unique, non-empty IDs.
    /// </param>
    /// <param name="edges">
    /// Edges with unique, non-empty IDs and endpoints in the supplied nodes.
    /// </param>
    public void Present(
        IReadOnlyList<AvaloniaStateGraphNode> nodes,
        IReadOnlyList<AvaloniaStateGraphEdge> edges
    ) {
        AvaloniaGraphCanvas.Node[] projectedNodes = nodes.Select(node =>
        {
            GraphNodeID id = NodeID(node.id);
            var record = new GraphNodeRecord(id, "state")
            {
                position = node.position
            };
            return new AvaloniaGraphCanvas.Node(
                record,
                node.title,
                [
                    new AvaloniaGraphCanvas.Port(
                        new GraphEndpoint(id, INPUT),
                        GraphPortDirection.Input,
                        "In",
                        "State",
                        "EditorControlBorderBrush"
                    ),
                    new AvaloniaGraphCanvas.Port(
                        new GraphEndpoint(id, OUTPUT),
                        GraphPortDirection.Output,
                        "Out",
                        "State",
                        "EditorControlBorderBrush"
                    )
                ],
                null,
                headerAccent: AvaloniaGraphCanvas.NodeAccent(id.value, node.color),
                isDefaultState: node.isDefault
            );
        }).ToArray();
        GraphEdgeRecord[] projectedEdges = edges.Select(static edge => new GraphEdgeRecord(
            EdgeID(edge.id),
            new GraphEndpoint(NodeID(edge.from), OUTPUT),
            new GraphEndpoint(NodeID(edge.to), INPUT)
        )).ToArray();
        m_canvas.Present(projectedNodes, projectedEdges, []);
    }

    /// <summary>
    /// Selects a state in the displayed graph, leaving the viewport intact.
    /// </summary>
    /// <param name="id">
    /// The displayed state ID, or an empty ID to clear the selection.
    /// </param>
    public void SelectState(Guid id) => m_canvas.SelectNodes(id == Guid.Empty ? [] : [NodeID(id)]);

    /// <summary>
    /// Centers and scales the current viewport to fit the displayed states.
    /// </summary>
    public void FrameAll() => m_canvas.FrameAll();

    /// <summary>
    /// Restores the snapshot positions after a queued move was rejected by the document.
    /// </summary>
    public void RejectMove() => m_canvas.RejectMove();

    /// <summary>
    /// Changes playback highlighting without replacing nodes, selections, or the viewport.
    /// </summary>
    /// <param name="state">
    /// Current state ID, or an empty ID to clear the state highlight.
    /// </param>
    /// <param name="destination">
    /// Destination state ID, or an empty ID when no transition is active.
    /// </param>
    /// <param name="transition">
    /// Active transition ID, or an empty ID when no transition is active.
    /// </param>
    /// <param name="progress">
    /// Normalized playback progress along the transition.
    /// </param>
    public void SetPlayback(
        Guid state,
        Guid destination,
        Guid transition,
        double progress
    ) => m_canvas.SetPlayback(
        state == Guid.Empty ? null : NodeID(state),
        destination == Guid.Empty ? null : NodeID(destination),
        transition == Guid.Empty ? null : EdgeID(transition),
        progress
    );

    private static GraphNodeID NodeID(Guid id) => new(id.ToString("D"));

    private static GraphEdgeID EdgeID(Guid id) => new(id.ToString("D"));
}
