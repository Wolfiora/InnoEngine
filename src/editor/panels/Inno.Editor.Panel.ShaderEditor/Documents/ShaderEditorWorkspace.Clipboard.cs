using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Core.Graphs;
using Inno.Editor.Graph;
using Inno.Rendering;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorWorkspace
{
    internal ShaderClipboardData Copy(Draft draft)
        => new(
            GraphDocumentCodec.Encode(
                ShaderGraphClipboard.Copy(documents.Controller(draft.source).document, draft.canvas.selectedNodes, serialization, context),
                serialization
            ),
            draft.source.id
        );

    internal bool CanPaste(
        Draft draft,
        ShaderClipboardData data
    ) {
        GraphDocument destination = documents.Controller(draft.source).document;
        GraphDocument fragment = GraphDocumentCodec.Decode(data.graph, serialization);
        HashSet<ShaderStage> existingStages = destination.nodes
            .Where(static node => node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)
            .Select(node => ShaderGraphDocument.Read(node, "settings", new ShaderGraphStageSettings(), serialization, context).stage)
            .ToHashSet();
        return !fragment.nodes.Where(static node => node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)
            .Select(node => ShaderGraphDocument.Read(node, "settings", new ShaderGraphStageSettings(), serialization, context).stage)
            .Any(existingStages.Contains);
    }

    internal void Paste(
        Draft draft,
        ShaderClipboardData clipboard
    ) {
        if (!CanPaste(draft, clipboard))
        {
            throw new InvalidOperationException("The shader already contains an output for one of the copied stages.");
        }
        GraphDocumentController controller = documents.Controller(draft.source);
        ShaderGraphPasteResult result = ShaderGraphClipboard.Paste(
            controller.document,
            GraphDocumentCodec.Decode(clipboard.graph, serialization),
            clipboard.owner == draft.source.id,
            draft.activeStage,
            serialization,
            context
        );
        controller.ReplaceDocument(result.document, "Paste Shader Nodes");
        draft.canvas.SelectNodes(result.insertedNodes);
        documents.Observe(draft.source);
    }
}

internal sealed record ShaderClipboardData(
    byte[] graph,
    Guid owner
);
