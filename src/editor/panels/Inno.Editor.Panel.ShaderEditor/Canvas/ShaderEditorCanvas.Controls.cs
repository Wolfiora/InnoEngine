using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Editor.Core;
using Inno.Editor.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders.ImGui;
using Inno.Rendering;
using Inno.Rendering.Assets;
using Inno.Rendering.Assets.Authoring;
using Inno.Rendering.Shaders;

using EditorImGui = Inno.Editor.ImGui.ImGui;
using EditorUI = Inno.Editor.ImGui.EditorUISession;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorCanvas
{
    private void Controls(GraphNodeRecord node)
    {
        if (owner.drawers?.TryDraw(
            node.definitionID,
            new ShaderNodeDrawContext(node, owner.serialization, owner.context, (
                key,
                value,
                continuous
            ) => SetEncoded(node, key, value, continuous), owner.previews, m_inspection!, draft.source.readOnly)
        ) == true
        ) {
            return;
        }
        switch (node.definitionID)
        {
            case "inno.shader.constant":
                Scalar(node);
                break;
            case "inno.shader.binary":
                Choice(node, "operation", "add", ["add", "subtract", "multiply", "divide", "minimum", "maximum", "equal", "less-than"]);
                Choice(node, "type", "float", ["float", "float2", "float3", "float4", "int", "uint"]);
                break;
            case "inno.shader.construct":
                Choice(
                    node,
                    "type",
                    "float4",
                    ["float2", "float3", "float4", "int2", "int3", "int4", "uint2", "uint3", "uint4", "float3x3", "float4x4"]
                );
                break;
            case "inno.shader.select":
                Choice(node, "type", "float", ["float", "float2", "float3", "float4", "int", "uint", "bool"]);
                break;
            case "inno.shader.reroute":
                InspectorRow(
                    "reroute.type",
                    "Type",
                    () => EditorUI.current.widgets.ColoredText(
                        EditorPalette.textDisabled,
                        Read(node, "valueType", new ShaderGraphType { id = "float" }).CreateType().id
                    )
                );
                EditorUI.current.widgets.Hint("Forwards the complete port type without changing the value.");
                break;
            case "inno.shader.extract":
                Choice(node, "type", "float4", ["float2", "float3", "float4", "float3x3", "float4x4"]);
                int index = Read(node, "index", 0);
                InspectorRow("extract.component", "Component", () =>
                {
                    if (EditorImGui.InputInt("##component", ref index, 1, 100, 0) && index >= 0)
                    {
                        Set(node, "index", index);
                    }
                });
                break;
            case "inno.shader.sample":
                Choice(
                    node,
                    "type",
                    "sampled-texture2d",
                    ["sampled-texture2d", "sampled-texture2d-array", "sampled-texture3d", "sampled-texture-cube"]
                );
                bool level = Read(node, "explicitLevel", false);
                InspectorRow("sample.explicit-level", "Explicit LOD", () =>
                {
                    if (EditorImGui.Checkbox("##explicit-level", ref level))
                    {
                        Set(node, "explicitLevel", level);
                    }
                });
                break;
            case "inno.shader.stage-input":
                Input(node);
                break;
            case "inno.shader.source":
                Source(node);
                break;
            case ShaderGraphNodes.C_CALL_DEFINITION_ID:
                GraphCall(node);
                break;
            case ShaderGraphNodes.C_INPUT_DEFINITION_ID:
                GraphInputs(node);
                break;
            case ShaderGraphNodes.C_OUTPUT_DEFINITION_ID:
                GraphOutputs(node);
                break;
            case ShaderGraphDocument.C_OUTPUT_DEFINITION_ID:
                Output(node);
                break;
            case "inno.shader.storage-load":
            case "inno.shader.storage-store":
            case "inno.shader.storage-atomic-add":
                ShaderGraphType resource = Read(
                    node,
                    "resource",
                    new ShaderGraphType
                    {
                        isStorage = true,
                        storageElement = new() { id = "float4" },
                        access = RenderStorageAccess.ReadWrite
                    }
                );
                InspectorRow("storage.contract", "Contract", () =>
                {
                    if (EditorImGui.Button("Storage Contract…"))
                    {
                        EditorImGui.OpenPopup("##storage");
                    }
                });
                if (StoragePopup(ref resource))
                {
                    Set(node, "resource", resource);
                }
                EditorUI.current.widgets.WrappedText("Connect then → after to order memory effects.");
                break;
            case "inno.shader.discard":
                EditorUI.current.widgets.WrappedText("Discard fragments where condition is true.");
                break;
            default:
                EditorUI.current.widgets.ColoredText(EditorPalette.textDisabled, "Extension node");
                break;
        }
    }

    private void GraphCall(GraphNodeRecord node)
    {
        Guid selected = Read(node, "sourceId", Guid.Empty);
        string path = Read(node, "sourcePath", string.Empty);
        ShaderGraphNodeInterface nodeInterface = Read(node, ShaderGraphNodes.C_INTERFACE_KEY, new ShaderGraphNodeInterface());
        InspectorRow("graph-node.asset", "Node Graph", () =>
        {
            if (!EditorUI.current.widgets.BeginBoundedCombo(
                "##graph-node",
                selected == Guid.Empty ? "Choose Shader node…" : Path.GetFileName(path)
            )) {
                return;
            }
            try
            {
                foreach (AssetFileEntry entry in owner.assets
                    .GetFileSystemEntries(includeDirectories: false)
                    .Where(static entry => entry.extension == ".ishader")
                    .OrderBy(static entry => entry.assetPath.ToString(), StringComparer.Ordinal)
                ) {
                    Guid id = owner.documents.AssetID(entry);
                    if (id == draft.source.id)
                    {
                        continue;
                    }
                    ShaderGraphNodeInterface candidate;
                    try
                    {
                        candidate = owner.definitions.LoadGraphNodeInterface(id);
                    }
                    catch (Exception failure) when ((failure is InvalidOperationException or ArgumentException or FormatException)
                                                    && RetirementPendingException.Find(failure) is null)
                    {
                        continue;
                    }

                    if (!EditorImGui.Selectable(candidate.displayName + "  ·  " + entry.assetPath.localPath, id == selected))
                    {
                        continue;
                    }
                    SetValues(
                        node,
                        "Assign Graph Node",
                        ("sourceId", ShaderGraphDocument.Encode(id, owner.serialization, owner.context)),
                        ("sourcePath", ShaderGraphDocument.Encode(entry.assetPath.ToString(), owner.serialization, owner.context)),
                        (ShaderGraphNodes.C_INTERFACE_KEY, ShaderGraphDocument.Encode(candidate, owner.serialization, owner.context))
                    );
                    selected = id;
                    path = entry.assetPath.ToString();
                    nodeInterface = candidate;
                }
            }
            finally
            {
                EditorUI.current.widgets.EndBoundedCombo();
            }
        });
        EditorUI.current.widgets.DrawItemTooltip(path);
        InspectorRow(
            "graph-node.kind",
            "Kind",
            () => EditorUI.current.widgets.ColoredText(EditorPalette.textDisabled, nodeInterface.kind.ToString())
        );
        InspectorRow(
            "graph-node.effect",
            "Effect",
            () => EditorUI.current.widgets.ColoredText(EditorPalette.textDisabled, nodeInterface.effect.ToString())
        );
        if (nodeInterface.kind == ShaderGraphNodeKind.DomainOutput)
        {
            InspectorRow(
                "graph-node.role",
                "Target Role",
                () => EditorUI.current.widgets.ColoredText(EditorPalette.textDisabled, nodeInterface.role)
            );
        }
        RepairPorts(node);
    }

    private void GraphInputs(GraphNodeRecord node)
    {
        GraphInterfaceMetadata();
        ShaderGraphNodeInputSettings settings = Read(node, ShaderGraphDocument.C_SETTINGS_KEY, new ShaderGraphNodeInputSettings());
        GraphPorts(node, settings.ports, inputs: true, ports =>
        {
            settings.ports = ports;
            Set(node, ShaderGraphDocument.C_SETTINGS_KEY, settings);
        });
    }

    private void GraphOutputs(GraphNodeRecord node)
    {
        GraphInterfaceMetadata();
        ShaderGraphNodeOutputSettings settings = Read(node, ShaderGraphDocument.C_SETTINGS_KEY, new ShaderGraphNodeOutputSettings());
        GraphPorts(node, settings.ports, inputs: false, ports =>
        {
            settings.ports = ports;
            Set(node, ShaderGraphDocument.C_SETTINGS_KEY, settings);
        });
    }

    private void GraphInterfaceMetadata()
    {
        ShaderGraphNodeSettings settings = ShaderGraphNodes.ReadSettings(controller.document, owner.serialization, owner.context);
        string displayName = settings.displayName;
        InspectorRow("node-interface.name", "Node Name", () =>
        {
            bool changed = EditorImGui.InputText("##name", ref displayName, 256);
            Gesture();
            if (changed)
            {
                settings.displayName = displayName;
                SetGraphNodeSettings(settings, true);
            }
        });
        string createPath = settings.createPath;
        InspectorRow("node-interface.catalog", "Catalog", () =>
        {
            bool changed = EditorImGui.InputText("##catalog", ref createPath, 256);
            Gesture();
            if (changed)
            {
                settings.createPath = createPath;
                SetGraphNodeSettings(settings, true);
            }
        });
        int createOrder = settings.createOrder;
        InspectorRow("node-interface.order", "Order", () =>
        {
            bool changed = EditorImGui.InputInt("##order", ref createOrder, 1, 100, 0);
            Gesture();
            if (changed)
            {
                settings.createOrder = createOrder;
                SetGraphNodeSettings(settings, true);
            }
        });
        InspectorRow("node-interface.kind", "Kind", () =>
        {
            if (!EditorUI.current.widgets.BeginBoundedCombo("##kind", settings.kind.ToString()))
            {
                return;
            }
            try
            {
                foreach (ShaderGraphNodeKind kind in Enum.GetValues<ShaderGraphNodeKind>())
                {
                    if (EditorImGui.Selectable(kind.ToString(), settings.kind == kind))
                    {
                        settings.kind = kind;
                        SetGraphNodeSettings(settings);
                    }
                }
            }
            finally
            {
                EditorUI.current.widgets.EndBoundedCombo();
            }
        });
        if (settings.kind == ShaderGraphNodeKind.Function)
        {
            InspectorRow("node-interface.effect", "Effect", () =>
            {
                if (!EditorUI.current.widgets.BeginBoundedCombo("##effect", settings.effect.ToString()))
                {
                    return;
                }
                try
                {
                    foreach (ShaderGraphNodeEffect effect in Enum.GetValues<ShaderGraphNodeEffect>())
                    {
                        if (EditorImGui.Selectable(effect.ToString(), settings.effect == effect))
                        {
                            settings.effect = effect;
                            SetGraphNodeSettings(settings);
                        }
                    }
                }
                finally
                {
                    EditorUI.current.widgets.EndBoundedCombo();
                }
            });
        }

        if (settings.kind == ShaderGraphNodeKind.DomainOutput)
        {
            string role = settings.role;
            InspectorRow("node-interface.role", "Target Role", () =>
            {
                bool changed = EditorImGui.InputText("##role", ref role, 256);
                Gesture();
                if (changed)
                {
                    settings.role = role;
                    SetGraphNodeSettings(settings, true);
                }
            });
        }
    }

    private void SetGraphNodeSettings(
        ShaderGraphNodeSettings settings,
        bool continuous = false
    ) {
        GraphDocument candidate = controller.document.Clone();
        ShaderGraphNodes.WriteSettings(candidate, settings, owner.serialization, owner.context);
        Apply(candidate, "Edit Graph Node Interface", continuous ? draft.valueGesture : null);
    }

    private void GraphPorts(
        GraphNodeRecord node,
        ShaderGraphNodePortDefinition[] ports,
        bool inputs,
        Action<ShaderGraphNodePortDefinition[]> apply
    ) {
        EditorImGui.SeparatorText(inputs ? "Inputs" : "Outputs");
        for (int index = 0; index < ports.Length; index++)
        {
            EditorImGui.PushID(index);
            try
            {
                ShaderGraphNodePortDefinition port = ports[index];
                string id = port.id;
                InspectorRow("node-port.id", "Port " + (index + 1), () =>
                {
                    bool changed = EditorImGui.InputText("##id", ref id, 128);
                    Gesture();
                    if (changed)
                    {
                        ShaderGraphNodePortDefinition[] changedPorts = ports.ToArray();
                        changedPorts[index] = new()
                        {
                            id = id,
                            type = port.type,
                            required = port.required
                        };
                        apply(changedPorts);
                    }
                });
                InspectorRow("node-port.type", "Type", () =>
                {
                    if (!EditorUI.current.widgets.BeginBoundedCombo("##type", port.type.id))
                    {
                        return;
                    }
                    try
                    {
                        foreach (string type in new[]
                        {
                            "float",
                            "float2",
                            "float3",
                            "float4",
                            "int",
                            "int2",
                            "int3",
                            "int4",
                            "uint",
                            "uint2",
                            "uint3",
                            "uint4",
                            "bool",
                            "float3x3",
                            "float4x4",
                            "sampled-texture2d",
                            "sampled-texture2d-array",
                            "sampled-texture3d",
                            "sampled-texture-cube"
                        }

                        ) {
                            if (EditorImGui.Selectable(type, port.type.id == type))
                            {
                                ShaderGraphNodePortDefinition[] changedPorts = ports.ToArray();
                                changedPorts[index] = new()
                                {
                                    id = port.id,
                                    type = new()
                                    {
                                        id = type
                                    },
                                    required = port.required
                                };
                                apply(changedPorts);
                            }
                        }
                    }
                    finally
                    {
                        EditorUI.current.widgets.EndBoundedCombo();
                    }
                });
                if (inputs)
                {
                    bool required = port.required;
                    InspectorRow("node-port.required", "Required", () =>
                    {
                        if (!EditorImGui.Checkbox("##required", ref required))
                        {
                            return;
                        }
                        ShaderGraphNodePortDefinition[] changedPorts = ports.ToArray();
                        changedPorts[index] = new()
                        {
                            id = port.id,
                            type = port.type,
                            required = required
                        };
                        apply(changedPorts);
                    });
                }

                InspectorRow("node-port.remove", string.Empty, () =>
                {
                    if (EditorImGui.SmallButton("Remove"))
                    {
                        apply(
                            ports.Where((
                                _,
                                item
                            ) => item != index).ToArray()
                        );
                    }
                });
            }
            finally
            {
                EditorImGui.PopID();
            }
        }

        if (CenteredAddButton(inputs ? "Add Input" : "Add Output"))
        {
            string prefix = inputs ? "input" : "output";
            string id = prefix;
            for (int suffix = 2; ports.Any(port => port.id == id); suffix++)
            {
                id = prefix + suffix;
            }
            apply([..ports, new ShaderGraphNodePortDefinition() { id = id, type = new() { id = "float" }, required = false }]);
        }

        RepairPorts(node);
    }

    private void Scalar(GraphNodeRecord node)
    {
        string type = Read(node, "type", "float");
        InspectorRow("constant.type", "Type", () =>
        {
            if (!EditorUI.current.widgets.BeginBoundedCombo("##constant-type", type))
            {
                return;
            }
            try
            {
                foreach (string candidate in new[]
                {
                    "float",
                    "int",
                    "uint",
                    "bool"
                }

                ) {
                    if (EditorImGui.Selectable(candidate, type == candidate))
                    {
                        GraphSerializedValue value = candidate switch
                        {
                            "float" => ShaderGraphDocument.Encode(0f, owner.serialization, owner.context),
                            "int" => ShaderGraphDocument.Encode(0, owner.serialization, owner.context),
                            "uint" => ShaderGraphDocument.Encode(0u, owner.serialization, owner.context),
                            "bool" => ShaderGraphDocument.Encode(false, owner.serialization, owner.context),
                            _ => throw new InvalidOperationException("The selected constant type is unavailable.")
                        };
                        SetValues(
                            node,
                            "Change Constant Type",
                            ("type", ShaderGraphDocument.Encode(candidate, owner.serialization, owner.context)),
                            ("value", value)
                        );
                        type = candidate;
                    }
                }
            }
            finally
            {
                EditorUI.current.widgets.EndBoundedCombo();
            }
        });
        switch (type)
        {
            case "float":
                float number = Read(node, "value", 0f);
                InspectorRow("constant.value", "Value", () =>
                {
                    bool changed = EditorUI.current.widgets.CompactDragFloat("##value", ref number, 0.01f);
                    Gesture();
                    if (changed)
                    {
                        Set(node, "value", number, true);
                    }
                });
                break;
            case "bool":
                bool boolean = Read(node, "value", false);
                InspectorRow("constant.value", "Value", () =>
                {
                    if (EditorImGui.Checkbox("##value", ref boolean))
                    {
                        Set(node, "value", boolean);
                    }
                });
                break;
            case "int":
                int integer = Read(node, "value", 0);
                InspectorRow("constant.value", "Value", () =>
                {
                    bool integerChanged = EditorImGui.InputInt("##value", ref integer, 1, 100, 0);
                    Gesture();
                    if (integerChanged)
                    {
                        Set(node, "value", integer, true);
                    }
                });
                break;
            case "uint":
                string unsigned = Read(node, "value", 0u).ToString(CultureInfo.InvariantCulture);
                InspectorRow("constant.value", "Value", () =>
                {
                    bool unsignedChanged = EditorImGui.InputText("##value", ref unsigned, 32, ImGuiInputTextFlags.CharsDecimal);
                    Gesture();
                    if (unsignedChanged && uint.TryParse(unsigned, out uint value))
                    {
                        Set(node, "value", value, true);
                    }
                });
                break;
        }
    }

    private void Source(GraphNodeRecord node)
    {
        Guid selected = Read(node, "sourceId", Guid.Empty);
        string path = Read(node, "sourcePath", string.Empty);
        string selectedFunction = Read(node, "function", string.Empty);
        InspectorRow("source.library", "Library", () =>
        {
            if (!EditorUI.current.widgets.BeginBoundedCombo(
                "##library",
                selected == Guid.Empty ? "Choose source library…" : Path.GetFileName(path)
            )) {
                return;
            }
            try
            {
                foreach (AssetFileEntry entry in owner.assets
                    .GetFileSystemEntries(includeDirectories: false)
                    .Where(static entry => entry.assetPath.localPath.EndsWith(".ishadersource", StringComparison.OrdinalIgnoreCase))
                ) {
                    if (EditorImGui.Selectable(entry.assetPath.ToString(), owner.documents.AssetID(entry) == selected))
                    {
                        List<(string key, GraphSerializedValue value)> values =
                        [
                            ("sourceId", ShaderGraphDocument.Encode(owner.documents.AssetID(entry), owner.serialization, owner.context)),
                            ("sourcePath", ShaderGraphDocument.Encode(entry.assetPath.ToString(), owner.serialization, owner.context))
                        ];
                        if (owner.assets.TryLoad(entry.assetPath, out ShaderFunctionAsset? library) && library is not null)
                        {
                            GraphSerializedValue function = ShaderGraphDocument.Encode(
                                library.exports.FirstOrDefault() ?? string.Empty,
                                owner.serialization,
                                owner.context
                            );
                            values.Add(("function", function));
                        }
                        SetValues(node, "Assign Shader Function", values.ToArray());
                    }
                }
            }
            finally
            {
                EditorUI.current.widgets.EndBoundedCombo();
            }
        });
        EditorUI.current.widgets.DrawItemTooltip(path);
        if (selected == Guid.Empty)
        {
            EditorUI.current.widgets.ColoredText(
                EditorPalette.textDisabled,
                "Choose a library and one of its explicitly exported functions."
            );
        }
        else
        {
            if (owner.assets.TryLoad(selected, out ShaderFunctionAsset? library) && library is not null && !library.isMissing)
            {
                InspectorRow("source.function", "Function", () =>
                {
                    if (!EditorUI.current.widgets.BeginBoundedCombo(
                        "##function",
                        selectedFunction.Length == 0 ? "Choose exported function…" : selectedFunction
                    )) {
                        return;
                    }
                    try
                    {
                        foreach (string function in library.exports)
                        {
                            if (EditorImGui.Selectable(function, function == selectedFunction))
                            {
                                Set(node, "function", function);
                            }
                        }
                    }
                    finally
                    {
                        EditorUI.current.widgets.EndBoundedCombo();
                    }
                });
            }

            SourceSettings(selected);
        }

        RepairPorts(node);
    }

    private void Input(GraphNodeRecord node)
    {
        ShaderGraphInputSettings input = Read(node, "settings", new ShaderGraphInputSettings());
        string id = input.id;
        bool changed = false;
        InspectorRow("input.binding", "Binding ID", () => changed = EditorImGui.InputText("##binding", ref id, 256));
        Gesture();
        if (changed)
        {
            input.id = id;
            Set(node, "settings", input, true);
        }

        InspectorRow("input.source", "Source", () =>
        {
            if (!EditorUI.current.widgets.BeginBoundedCombo("##source", input.kind.ToString()))
            {
                return;
            }
            try
            {
                foreach (ShaderIrInputKind kind in Enum.GetValues<ShaderIrInputKind>())
                {
                    if (EditorImGui.Selectable(kind.ToString(), input.kind == kind))
                    {
                        input.kind = kind;
                        if (kind == ShaderIrInputKind.Storage)
                        {
                            input.type = new()
                            {
                                isStorage = true,
                                storageElement = new()
                                {
                                    id = "float4"
                                },
                                access = RenderStorageAccess.ReadWrite
                            };
                        }
                        else if (kind == ShaderIrInputKind.SampledTexture)
                        {
                            input.type = new()
                            {
                                id = "sampled-texture2d"
                            };
                        }
                        else if (input.type.isStorage || input.type.id.StartsWith("sampled-texture", StringComparison.Ordinal))
                        {
                            input.type = new()
                            {
                                id = "float4"
                            };
                        }
                        if (kind == ShaderIrInputKind.Builtin)
                        {
                            string stageID = Read(node, "stage", string.Empty);
                            GraphNodeRecord? output = stageID.Length == 0 ? null : controller.document.FindNode(new GraphNodeID(stageID));
                            if (output is not null && Read(output, "settings", new ShaderGraphStageSettings()).stage == ShaderStage.Compute)
                            {
                                input.semantic = "global-invocation-id";
                                input.type = new()
                                {
                                    id = "uint3"
                                };
                            }
                        }

                        Set(node, "settings", input);
                    }
                }
            }
            finally
            {
                EditorUI.current.widgets.EndBoundedCombo();
            }
        });
        string type = input.type.id;
        if (input.kind == ShaderIrInputKind.Storage)
        {
            InspectorRow("input.storage", "Contract", () =>
            {
                if (EditorImGui.Button("Storage Contract…"))
                {
                    EditorImGui.OpenPopup("##storage");
                }
            });
            ShaderGraphType resource = input.type;
            if (StoragePopup(ref resource))
            {
                input.type = resource;
                Set(node, "settings", input);
            }
        }
        else
        {
            InspectorRow("input.type", "Type", () =>
            {
                if (!EditorUI.current.widgets.BeginBoundedCombo("##type", type))
                {
                    return;
                }
                try
                {
                    foreach (string candidate in new[]
                    {
                        "float",
                        "float2",
                        "float3",
                        "float4",
                        "int",
                        "int2",
                        "int3",
                        "int4",
                        "uint",
                        "uint2",
                        "uint3",
                        "uint4",
                        "bool",
                        "float3x3",
                        "float4x4",
                        "sampled-texture2d",
                        "sampled-texture2d-array",
                        "sampled-texture3d",
                        "sampled-texture-cube"
                    }

                    ) {
                        if (EditorImGui.Selectable(candidate, type == candidate))
                        {
                            input.type = new()
                            {
                                id = candidate
                            };
                            Set(node, "settings", input);
                        }
                    }
                }
                finally
                {
                    EditorUI.current.widgets.EndBoundedCombo();
                }
            });
        }
        string semantic = input.semantic;
        bool semanticChanged = false;
        InspectorRow("input.semantic", "Semantic", () => semanticChanged = EditorImGui.InputText("##semantic", ref semantic, 256));
        Gesture();
        if (semanticChanged)
        {
            input.semantic = semantic;
            Set(node, "settings", input, true);
        }

        EditorUI.current.widgets.DrawItemTooltip(
            "Stage semantic, not a native expression. Builtins must be supported by the selected stage and target; compute invocation IDs use uint3."
        );
        int location = input.location;
        bool locationChanged = false;
        InspectorRow("input.location", "Location", () => locationChanged = EditorImGui.InputInt("##location", ref location, 1, 100, 0));
        Gesture();
        if (locationChanged && location >= 0)
        {
            input.location = location;
            Set(node, "settings", input, true);
        }

        if (input.kind is ShaderIrInputKind.Uniform or ShaderIrInputKind.SampledTexture or ShaderIrInputKind.Storage)
        {
            DrawParameter(input);
        }

        if (input.kind == ShaderIrInputKind.SampledTexture)
        {
            bool expanded = draft.expandedPreviews.Contains(node.id);
            InspectorRow("input.preview", "Preview", () =>
            {
                if (EditorImGui.Checkbox("##preview", ref expanded))
                {
                    if (expanded)
                    {
                        draft.expandedPreviews.Add(node.id);
                    }
                    else
                    {
                        draft.expandedPreviews.Remove(node.id);
                    }
                }
            });
            if (expanded)
            {
                ShaderDefinition definition = ShaderGraphDocument.ReadDefinition(controller.document, owner.serialization, owner.context);
                TextureAsset? texture = definition.properties.FirstOrDefault(value => value.id.value == input.id).defaultValue.texture;
                if (texture is not null && owner.previews.TryGetTexture(texture, out EditorPreviewHandle preview))
                {
                    owner.previews.Draw(preview, new Vector2(120 * canvas.zoom, 120 * canvas.zoom));
                }
                else
                {
                    EditorUI.current.widgets.ColoredText(
                        EditorPalette.textDisabled,
                        texture is null ? "No default texture" : "Preparing preview…"
                    );
                }
            }
        }
    }

    private void Output(GraphNodeRecord node)
    {
        ShaderGraphStageSettings stage = Read(node, "settings", new ShaderGraphStageSettings());
        InspectorRow(
            "output.passes",
            "Passes",
            () => EditorUI.current.widgets.ColoredText(
                EditorPalette.textDisabled,
                string.Join(
                    ", ",
                    ShaderGraphPrograms
                        .Read(controller.document, owner.serialization, owner.context)
                        .Where(program => program.stages.Contains(node.id.value, StringComparer.Ordinal))
                        .Select(static program => program.pass)
                )
            )
        );
        InspectorRow("output.settings", "Settings", () =>
        {
            if (EditorImGui.Button("Stage & Pass Settings…"))
            {
                EditorImGui.OpenPopup("##stage-settings");
            }
        });
        StageSettingsPopup(node, stage);
        if (stage.stage == ShaderStage.Compute)
        {
            int x = stage.threadsX;
            int y = stage.threadsY;
            int z = stage.threadsZ;
            InspectorRow("output.threads-x", "Threads X", () =>
            {
                if (EditorImGui.InputInt("##threads-x", ref x, 1, 100, 0) && x > 0)
                {
                    stage.threadsX = x;
                    Set(node, "settings", stage);
                }
            });
            InspectorRow("output.threads-y", "Threads Y", () =>
            {
                if (EditorImGui.InputInt("##threads-y", ref y, 1, 100, 0) && y > 0)
                {
                    stage.threadsY = y;
                    Set(node, "settings", stage);
                }
            });
            InspectorRow("output.threads-z", "Threads Z", () =>
            {
                if (EditorImGui.InputInt("##threads-z", ref z, 1, 100, 0) && z > 0)
                {
                    stage.threadsZ = z;
                    Set(node, "settings", stage);
                }
            });
        }
    }

    private void Choice(
        GraphNodeRecord node,
        string key,
        string defaultValue,
        string[] values
    ) {
        string current = Read(node, key, defaultValue);
        InspectorRow("choice." + key, EditorDisplayNames.Nicify(key), () =>
        {
            if (!EditorUI.current.widgets.BeginBoundedCombo("##" + key, current))
            {
                return;
            }
            try
            {
                foreach (string candidate in values)
                {
                    if (EditorImGui.Selectable(candidate, current == candidate))
                    {
                        Set(node, key, candidate);
                    }
                }
            }
            finally
            {
                EditorUI.current.widgets.EndBoundedCombo();
            }
        });
    }

    private void Gesture()
    {
        if (EditorImGui.IsItemActivated())
        {
            draft.valueGesture = Guid.NewGuid().ToString("N");
        }
    }
}
