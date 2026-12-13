using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Inno.Core.Collections;
using Inno.Editor.Shaders;
using Inno.Rendering;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel
{
    private readonly ShaderNodeLabels m_nodeLabels = new();
    private readonly GraphNodePalette m_palette = new();
    private readonly Dictionary<Guid, GraphViewKey> m_lastViews = [];
    private readonly Dictionary<(Guid document, GraphViewKey view), GraphViewState> m_viewStates = [];
    private ShaderGraphView[] m_views = [];
    private GraphViewKey m_viewKey;
    private bool m_changingViewPicker;
    private bool m_applyViewState;

    private void SetDocumentView(Guid document)
    {
        RememberView();
        m_viewKey = m_lastViews.GetValueOrDefault(document);
        m_views = [];
        m_applyViewState = true;
        GraphViewPicker.IsVisible = false;
    }

    private ShaderGraphView? UpdateViews(
        ShaderDocuments documents,
        ShaderGraphSnapshot snapshot
    ) {
        if (m_snapshot?.token != snapshot.token)
        {
            IReadOnlyList<ShaderGraphView> views = documents.ReadViews(snapshot.document);
            bool multiplePasses = views.Count(static view => view.stageID is null) > 1;
            m_views = views.Where(view => view.stageID is not null || multiplePasses).ToArray();
            int selected = Array.FindIndex(m_views, view => ViewKey(view) == m_viewKey);
            if (selected < 0 && m_viewKey != default)
            {
                m_viewKey = default;
                m_applyViewState = true;
            }
            m_changingViewPicker = true;
            try
            {
                GraphViewPicker.ItemsSource = new[] { "All Stages" }.Concat(m_views.Select(ViewLabel)).ToArray();
                GraphViewPicker.SelectedIndex = selected + 1;
                GraphViewPicker.IsVisible = m_views.Length > 1;
            }
            finally
            {
                m_changingViewPicker = false;
            }
        }
        return Array.Find(m_views, view => ViewKey(view) == m_viewKey);
    }

    private void ChangeGraphView()
    {
        int index = GraphViewPicker.SelectedIndex;
        if (m_changingViewPicker || index < 0 || index > m_views.Length)
        {
            return;
        }
        GraphViewKey next = index == 0 ? default : ViewKey(m_views[index - 1]);
        if (next != m_viewKey)
        {
            RememberView();
            m_viewKey = next;
            m_applyViewState = true;
            m_refresh = true;
        }
    }

    private void RememberView()
    {
        if (m_snapshot?.isAvailable == true && !m_applyViewState)
        {
            m_lastViews[m_document] = m_viewKey;
            m_viewStates[(m_document, m_viewKey)] = new GraphViewState(
                Canvas.viewport,
                Canvas.selectedNodes.ToArray(),
                Canvas.selectedEdge
            );
        }
    }

    private void ApplyGraphViewState(
        IReadOnlySet<GraphNodeID> nodes,
        IReadOnlyList<GraphEdgeRecord> edges
    ) {
        if (!m_applyViewState)
        {
            return;
        }
        m_applyViewState = false;
        if (m_viewStates.TryGetValue((m_document, m_viewKey), out GraphViewState state))
        {
            Canvas.RestoreViewport(state.viewport);
            Canvas.SelectNodes(state.nodes.Where(nodes.Contains));
            if (state.edge is { } edge && edges.Any(candidate => candidate.id == edge))
            {
                Canvas.SelectEdge(edge);
            }
        }
        else
        {
            Canvas.SelectNodes([]);
            Canvas.FrameAll();
        }
        SelectNodes();
    }

    private void AddCrossStageLinks(ContextMenu menu)
    {
        if (m_viewKey == default || m_snapshot is not { } snapshot || Canvas.selectedNodes.Count != 1
            || Array.Find(m_views, view => ViewKey(view) == m_viewKey) is not { } scope
        ) {
            return;
        }
        GraphNodeID selected = Canvas.selectedNodes.Single();
        GraphNodeID[] neighbors = snapshot.document.edges
            .Where(edge => edge.input.nodeID == selected || edge.output.nodeID == selected)
            .Select(edge => edge.input.nodeID == selected ? edge.output.nodeID : edge.input.nodeID)
            .Where(id => !scope.nodes.Contains(id))
            .Distinct()
            .ToArray();
        if (neighbors.Length == 0)
        {
            return;
        }
        var links = new MenuItem { Header = "Jump to Connected Node" };
        foreach (GraphNodeID neighbor in neighbors)
        {
            int stageIndex = Array.FindIndex(m_views, view => (
                view.stageID is not null && view.pass == scope.pass && view.nodes.Contains(neighbor)
            ));
            string label = stageIndex < 0 ? "All Stages" : ViewLabel(m_views[stageIndex]);
            string title = snapshot.document.FindNode(neighbor) is { } node
                           ? m_graphLabels?.titles.GetValueOrDefault(neighbor) ?? m_nodeLabels.NodeTitle(node.definitionID)
                           : neighbor.value;
            links.Items.Add(
                Item($"{label} · {title}", () =>
                {
                    GraphViewPicker.SelectedIndex = stageIndex + 1;
                    m_newSelection = [neighbor];
                    m_nodeToReveal = neighbor;
                    m_refresh = true;
                })
            );
        }
        menu.Items.Add(links);
    }

    private string ViewLabel(ShaderGraphView view)
    {
        if (view.stageID is not { } id)
        {
            return view.pass;
        }
        string stage = view.stage == ShaderStage.None ? id.value : view.stage.ToString();
        if (m_views.Count(candidate => candidate.stageID is not null && candidate.pass == view.pass && candidate.stage == view.stage) > 1)
        {
            stage = $"{stage} ({id.value})";
        }
        bool hasPassOptions = m_views.Any(static candidate => candidate.stageID is null);
        return view.pass.Length == 0 || !hasPassOptions ? stage : $"{view.pass} › {stage}";
    }

    private GraphViewKey ViewKey(ShaderGraphView view) => new(view.pass, view.stageID);

    private readonly record struct GraphViewKey(
        string? pass,
        GraphNodeID? stage
    );

    private readonly record struct GraphViewState(
        (GraphPosition pan, float zoom) viewport,
        GraphNodeID[] nodes,
        GraphEdgeID? edge
    );
}
