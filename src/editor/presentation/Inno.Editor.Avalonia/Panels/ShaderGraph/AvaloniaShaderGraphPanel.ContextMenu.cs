using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Inno.Assets.Pipeline;
using Inno.Core.Graphs;
using Inno.Editor.Assets;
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
        GraphNodeID? subgraph = Canvas.selectedNodes.Count == 1 && IsSubgraph(Canvas.selectedNodes.Single())
                                ? Canvas.selectedNodes.Single()
                                : null;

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
        if (subgraph is { } call)
        {
            menu.Items.Add(Item("Open Subgraph", () => QueueOpenSubgraph(call)));
        }
        if (Canvas.selectedNodes.Count == 1
            && m_snapshot?.document.FindNode(Canvas.selectedNodes.Single()) is { } selected
            && m_interactions.TryGetModule(out ShaderDocuments? documents) && documents is not null
            && documents.TryGetSourceFunctionFile(selected, out AssetFileEntry sourceFile)
        ) {
            EditorObjectReference reference = EditorObjectReference.Capture(sourceFile);
            menu.Items.Add(Item("Open Source Code", () => m_enqueue(() => OpenSourceCode(reference, sourceFile.assetPath.ToString()))));
        }
        AddCrossStageLinks(menu);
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
                Item("Group Nodes", () => QueueSelectionAction(ShaderActionIDs.GROUP), editable && Canvas.selectedNodes.Count > 1),
                Item("Ungroup Nodes", () => QueueSelectionAction(ShaderActionIDs.UNGROUP), editable && nodes)
            )
        );
        if (shader && nodes && m_snapshot is { } snapshot
            && TryResolve(m_document, out _, out _, out AssetFileEntry entry, out _)
        ) {
            EditorActionRequest request = m_interactions.CreateRequest(
                ShaderActionIDs.COLLAPSE_SUBGRAPH,
                CaptureSelection(snapshot),
                [EditorObjectReference.Capture(entry)]
            );
            EditorActionAvailability availability = m_interactions.Query(request);
            MenuItem extract = Item("Extract Subgraph…", () => m_enqueue(() => Execute(request)), availability.canExecute);
            if (!availability.canExecute)
            {
                ToolTip.SetTip(extract, availability.reason);
                ToolTip.SetShowOnDisabled(extract, true);
            }
            menu.Items.Add(extract);
        }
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

    private void OpenSourceCode(
        EditorObjectReference reference,
        string path
    ) {
        EditorActionResult result = m_interactions.Execute(new EditorActionRequest(AssetActionIDs.OPEN, [reference]));
        EditorDocumentContext? source = m_interactions.documents.documents.FirstOrDefault(
            document => document.assetPath == path && document.providerID == ShaderFunctionDocuments.PROVIDER_ID
        );
        if (result.succeeded && source is not null)
        {
            _ = OpenSourceTab(source.documentID);
        }
        else
        {
            GraphStatus.Text = result.succeeded ? "The ShaderSource document is unavailable." : result.message;
        }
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
