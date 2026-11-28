using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets.Pipeline;
using Inno.Core.Graphs;
using Inno.Editor.Interactions;
using Inno.Rendering;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

public sealed partial class ShaderDocuments
{
    internal EditorActionState QueryPaste(
        AssetFileEntry entry,
        ShaderGraphPaste paste
    ) {
        if (!TryGet(entry, out ShaderDocument source) || source.readOnly || paste.data is null || paste.data.Length == 0)
        {
            return new EditorActionState(true, false, unavailableReason: "A writable Shader document and copied fragment are required.");
        }
        GraphDocument destination = Read(source).document;
        GraphDocument fragment = GraphDocumentCodec.Decode(paste.data, m_serialization);
        if (paste.stageID is null || paste.stageID.Length != 0
            && destination.FindNode(new GraphNodeID(paste.stageID))?.definitionID != ShaderGraphDocument.C_OUTPUT_DEFINITION_ID
        ) {
            return new EditorActionState(true, false, unavailableReason: "The explicitly selected destination stage is unavailable.");
        }
        if (paste.stageID.Length == 0)
        {
            foreach (GraphNodeRecord node in fragment.nodes)
            {
                string stage = ShaderGraphDocument.Read(node, "stage", string.Empty, m_serialization, context);
                if (stage.Length != 0 && fragment.FindNode(new GraphNodeID(stage)) is null
                    && (paste.sourceAssetID != source.id || destination.FindNode(new GraphNodeID(stage)) is null)
                ) {
                    return new EditorActionState(true, false, unavailableReason: "Choose a destination stage for the copied nodes.");
                }
            }
        }
        HashSet<ShaderStage> existingStages = destination.nodes
            .Where(static node => node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)
            .Select(node => ShaderGraphDocument.Read(node, "settings", new ShaderGraphStageSettings(), m_serialization, context).stage)
            .ToHashSet();
        bool duplicates = fragment.nodes.Where(static node => node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)
            .Select(node => ShaderGraphDocument.Read(node, "settings", new ShaderGraphStageSettings(), m_serialization, context).stage)
            .Any(existingStages.Contains);
        return duplicates
               ? new EditorActionState(true, false, unavailableReason: "The Shader already contains one of the copied stages.")
               : EditorActionState.enabled;
    }

    internal EditorActionResult PasteGraph(EditorActionContext<AssetFileEntry, ShaderGraphPaste> action)
    {
        ShaderDocument source = Open(action.target);
        ShaderGraphSnapshot snapshot = Read(source);
        if (source.documentID != action.argument.documentID || snapshot.token != action.argument.revision)
        {
            return EditorActionResult.Failure(EditorActionStatus.Conflict, "The Shader destination changed after paste was prepared.");
        }
        GraphDocument fragment = GraphDocumentCodec.Decode(action.argument.data, m_serialization);
        ShaderGraphPasteResult pasted = ShaderGraphClipboard.Paste(
            snapshot.document,
            fragment,
            action.argument.sourceAssetID == source.id,
            action.argument.stageID.Length == 0 ? null : new GraphNodeID(action.argument.stageID),
            m_serialization,
            context
        );
        var edit = new ShaderGraphEdit
        {
            assignment = CaptureAssignment(source, pasted.document, snapshot.token),
            name = "Paste Shader Nodes"
        };
        EditorActionResult result = ApplyEdit(edit, action.operationID, action.cancellationToken);
        return result.succeeded
               ? EditorActionResult.SuccessWithValues(InsertedNodes(pasted), EditorObjectReference.Capture(action.target))
               : result;
    }

    internal EditorActionResult DuplicateSelection(EditorActionContext<AssetFileEntry, ShaderGraphSelection> action)
    {
        EditorActionResult? failure = PrepareSelection(action, out ShaderDocument source, out ShaderGraphSnapshot snapshot);
        if (failure is not null)
        {
            return failure;
        }
        GraphNodeID[] nodes = action.argument.nodeIDs.Select(static value => new GraphNodeID(value)).ToArray();
        ShaderGraphPasteResult pasted = ShaderGraphClipboard.Paste(
            snapshot.document,
            ShaderGraphClipboard.Copy(snapshot.document, nodes, m_serialization, context),
            true,
            action.argument.stageID.Length == 0 ? null : new GraphNodeID(action.argument.stageID),
            m_serialization,
            context
        );
        return CompleteSelection(action, source, snapshot, pasted.document, "Duplicate Shader Nodes", InsertedNodes(pasted));
    }

    private static IReadOnlyDictionary<string, string> InsertedNodes(ShaderGraphPasteResult pasted)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        int index = 0;
        foreach (GraphNodeID node in pasted.insertedNodes)
        {
            values.Add("node/" + index.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), node.value);
            index++;
        }
        return values;
    }
}
