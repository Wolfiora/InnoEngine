using System;
using System.Collections.Generic;
using System.Linq;
using Inno.Assets;
using Inno.Assets.Pipeline;
using Inno.Core.Collections;
using Inno.Core.Serialization;
using Inno.Editor.Interactions;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

namespace Inno.Editor.Shaders;

[EditorAction(
    ShaderActionIDs.CREATE_OUTPUT,
    transactional = true,
    description = "Creates an output node in the open shader graph."
)]
internal sealed class CreateShaderOutput(
    ShaderDocuments documents,
    SerializationRegistry serialization,
    AssetPipeline assets
) : EditorAction<AssetFileEntry, ShaderOutputCreation>
{
    private readonly ShaderGraphDocument m_shaderGraphDocument = new();
    private readonly ShaderGraphPrograms m_shaderGraphPrograms = new();

    private readonly AssetSerializationContext m_assetSerializationContext = new();

    /// <summary>
    /// Evaluates whether the requested change can be applied to the current generation.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The validated editor action state that represents the completed operation.
    /// </returns>
    protected override EditorActionAvailability Query(EditorActionContext<AssetFileEntry, ShaderOutputCreation> context)
    {
        if (!documents.TryGet(context.target, out ShaderDocument source)
            || source.readOnly
            || !Enum.IsDefined(context.argument.stage)
        ) {
            return EditorActionAvailability.Unavailable("The Shader is not open, is read-only, or the stage is invalid.");
        }
        GraphDocument graph = documents.Read(source).document;
        if (m_shaderGraphDocument.ReadTarget(graph, serialization, m_assetSerializationContext.Create(assets)).Length != 0)
        {
            return EditorActionAvailability.Unavailable("A Shader with a selected target cannot add stage outputs.");
        }
        bool exists = graph.nodes
            .Where(static node => node.definitionID == ShaderGraphDocument.OUTPUT_DEFINITION_ID)
            .Any(
                node => (
                    m_shaderGraphDocument.Read(
                        node,
                        "settings",
                        new ShaderGraphStageSettings(),
                        serialization,
                        m_assetSerializationContext.Create(assets)
                    ).stage == context.argument.stage
                )
            );
        return exists
               ? EditorActionAvailability.Unavailable("The Shader already contains an output for this stage.")
               : EditorActionAvailability.available;
    }

    /// <summary>
    /// Executes the prepared operation and publishes only a completed result.
    /// </summary>
    /// <param name="context">
    /// The operation scope that provides state, services, and ownership boundaries.
    /// </param>
    /// <returns>
    /// The operation outcome and any produced identities.
    /// </returns>
    protected override EditorActionResult Execute(EditorActionContext<AssetFileEntry, ShaderOutputCreation> context)
    {
        ShaderDocument source = documents.Open(context.target);
        ShaderGraphSnapshot controller = documents.Read(source);
        if (source.documentID != context.argument.documentID || controller.token != context.argument.revision)
        {
            return EditorActionResult.Failure(
                EditorActionStatus.Conflict,
                "The Shader document changed after output creation was prepared."
            );
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(context.argument.nodeID);
        if (!float.IsFinite(context.argument.x) || !float.IsFinite(context.argument.y))
        {
            return EditorActionResult.Failure(EditorActionStatus.InvalidArguments, "The output position must be finite.");
        }
        GraphDocument graph = controller.document.Clone();
        ShaderDefinition definition = m_shaderGraphDocument.ReadDefinition(
            graph,
            serialization,
            m_assetSerializationContext.Create(assets)
        );
        ShaderStage stage = context.argument.stage;
        ShaderProgramKind kind = stage == ShaderStage.Compute
                                 ? ShaderProgramKind.Compute
                                 : ShaderProgramKind.Raster;
        ShaderGraphPassProgram[] programs = m_shaderGraphPrograms.Read(graph, serialization, m_assetSerializationContext.Create(assets));
        ShaderGraphPassProgram? incomplete = kind == ShaderProgramKind.Raster
                                             ? programs.FirstOrDefault(
                                                 program => (
                                                     definition.passes.Any(pass => pass.name == program.pass && pass.programKind == kind)
                                                     && !program.stages
                                                         .Select(id => graph.FindNode(new GraphNodeID(id)))
                                                         .OfType<GraphNodeRecord>()
                                                         .Any(
                                                             node => (
                                                                 m_shaderGraphDocument.Read(
                                                                     node,
                                                                     "settings",
                                                                     new ShaderGraphStageSettings(),
                                                                     serialization,
                                                                     m_assetSerializationContext.Create(assets)
                                                                 ).stage == context.argument.stage
                                                             )
                                                         )
                                                 )
                                             )
                                             : null;
        string name;
        string[] stages;
        if (incomplete is ShaderGraphPassProgram existing && existing.pass is not null)
        {
            name = existing.pass;
            stages = existing.stages;
        }
        else
        {
            string prefix = kind.ToString();
            name = prefix;
            for (int suffix = 2; definition.passes.Any(pass => pass.name == name); suffix++)
            {
                name = prefix + " " + suffix;
            }
            definition.passes = [..definition.passes, new ShaderPassDefinition(name, kind)];
            graph.SetMetadata(
                ShaderGraphDocument.DEFINITION_KEY,
                m_shaderGraphDocument.Encode(
                    serialization.Serialize(definition, m_assetSerializationContext.Create(assets)),
                    serialization,
                    m_assetSerializationContext.Create(assets)
                )
            );
            stages = [];
        }

        var id = new GraphNodeID(context.argument.nodeID);
        var node = new GraphNodeRecord(id, ShaderGraphDocument.OUTPUT_DEFINITION_ID)
        {
            position = new GraphPosition(context.argument.x, context.argument.y)
        };
        node.SetValue(
            "settings",
            m_shaderGraphDocument.Encode(
                new ShaderGraphStageSettings
                {
                    stage = stage,
                    outputs = stage == ShaderStage.Compute
                              ? []
                              : [new ShaderGraphOutput()
                              {
                                  id = stage == ShaderStage.Vertex ? "position" : "color",
                                  kind = stage == ShaderStage.Vertex ? ShaderIrOutputKind.ClipPosition : ShaderIrOutputKind.Color
                              }]
                },
                serialization,
                m_assetSerializationContext.Create(assets)
            )
        );
        graph.AddNode(node);
        graph = m_shaderGraphPrograms.Bind(
            graph,
            name,
            stages.Select(static value => new GraphNodeID(value)).Append(id),
            serialization,
            m_assetSerializationContext.Create(assets)
        );
        var edit = new ShaderGraphEdit
        {
            assignment = documents.CaptureAssignment(source, graph, controller.token),
            name = "Create " + stage + " Output"
        };
        EditorActionResult result = documents.ApplyEdit(edit, context.operationID, context.cancellationToken);
        return result.succeeded
               ? EditorActionResult.SuccessWithValues(
                   new Dictionary<string, string> { ["nodeID"] = id.value, ["stageID"] = id.value },
                   EditorObjectReference.Capture(context.target)
               )
               : result;
    }
}
