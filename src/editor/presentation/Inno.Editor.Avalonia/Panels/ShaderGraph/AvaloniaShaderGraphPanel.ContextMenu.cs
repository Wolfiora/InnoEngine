using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Core.Graphs;
using Inno.Editor.Interactions;
using Inno.Editor.Shaders;
using Inno.Rendering;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Avalonia;

internal sealed partial class AvaloniaShaderGraphPanel
{
    private void OnCanvasContextRequested(
        object? sender,
        ContextRequestedEventArgs args
    ) {
        bool pointer = args.TryGetPosition(Canvas, out Point point);
        GraphPosition position = pointer ? Canvas.ToGraph(point) : Canvas.FindInsertionPosition();
        bool available = m_snapshot?.isAvailable == true;
        bool nodes = Canvas.selectedNodes.Count != 0;
        bool selection = nodes || Canvas.selectedEdge is not null;
        bool editable = Canvas.canEdit;
        bool shader = available && !ShaderGraphNodes.IsNodeGraph(m_snapshot!.document);
        string? checkUnavailable = shader ? m_getCheckUnavailableReason(activeAssetID) : null;

        var output = new MenuItem { Header = "Add Output", IsEnabled = editable };
        foreach (ShaderStage stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment, ShaderStage.Compute })
        {
            output.Items.Add(Item(stage.ToString(), () => QueueOutput(stage, position)));
        }
        var menu = new ContextMenu { Placement = pointer ? PlacementMode.Pointer : PlacementMode.Bottom };
        menu.Items.Add(
            Item("Add Node…", () =>
            {
                m_nodeInsertion = position;
                m_nodeTypeFlyout.ShowAt(Canvas);
            }, editable && m_nodeTypes.Length != 0)
        );
        menu.Items.Add(output);
        menu.Items.Add(new Separator());
        menu.Items.Add(
            Group(
                "Edit",
                HistoryItem("Undo", "editor/undo"),
                HistoryItem("Redo", "editor/redo"),
                new Separator(),
                Item("Cut", () => QueueSelectionAction(ShaderActionIDs.CUT), editable && nodes),
                Item("Copy", () => QueueSelectionAction(ShaderActionIDs.COPY), available && nodes),
                Item("Paste", QueuePaste, editable && m_clipboard is not null),
                Item("Duplicate", () => QueueSelectionAction(ShaderActionIDs.DUPLICATE), editable && nodes),
                Item("Disconnect", () => QueueSelectionAction(ShaderActionIDs.DISCONNECT), editable && nodes),
                Item("Delete", () => QueueSelectionAction(ShaderActionIDs.DELETE), editable && selection)
            )
        );
        menu.Items.Add(
            Group(
                "Arrange",
                Item("Frame All", Canvas.FrameAll, available),
                Item("Format Graph", () => QueueSelectionAction(ShaderActionIDs.FORMAT), editable),
                Item("Group Nodes", () => QueueSelectionAction(ShaderActionIDs.GROUP), editable && nodes),
                Item("Ungroup Nodes", () => QueueSelectionAction(ShaderActionIDs.UNGROUP), editable && nodes)
            )
        );
        menu.Items.Add(
            Group(
                "Document",
                Item("Save", () => QueueTargetAction(ShaderActionIDs.SAVE), editable),
                Item("Reload", () => QueueTargetAction(ShaderActionIDs.RELOAD), available),
                Item(
                    checkUnavailable is null ? "Check Draft" : $"Check Draft · {checkUnavailable}",
                    RequestDraftCheck,
                    shader && checkUnavailable is null
                )
            )
        );
        args.Handled = true;
        menu.Open(Canvas);
    }

    private void RequestDraftCheck()
    {
        SelectNodes();
        Guid document = m_document;
        m_enqueue(() =>
        {
            if (document == m_document && TryResolve(document, out _, out ShaderDocument source, out _, out _))
            {
                m_requestCheck(source.id);
            }
        });
    }

    private MenuItem HistoryItem(
        string title,
        string action
    ) {
        var request = new EditorActionRequest(action);
        return Item(title, () => m_enqueue(() => Execute(request)), m_interactions.Query(request).canExecute);
    }

    private static MenuItem Group(
        string title,
        params Control[] items
    ) => new() { Header = title, ItemsSource = items };

    private static MenuItem Item(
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
}
