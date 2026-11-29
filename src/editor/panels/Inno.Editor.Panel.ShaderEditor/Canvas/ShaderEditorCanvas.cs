using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Inno.Assets.Pipeline;
using Inno.Core.Execution;
using Inno.Core.Graphs;
using Inno.Editor.Core;
using Inno.Editor.Graph;
using Inno.Editor.Graph.ImGui;
using Inno.Editor.ImGui;
using Inno.Editor.Inspection;
using Inno.Editor.Inspection.ImGui;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Editor.Shaders;
using Inno.Editor.Shaders.ImGui;
using Inno.Rendering.Assets;
using Inno.Rendering.Shaders;

using EditorUI = Inno.Editor.ImGui.EditorUISession;
using ImGuiApi = Inno.Editor.ImGui.ImGui;

namespace Inno.Editor.Panel.ShaderEditor;

internal sealed partial class ShaderEditorCanvas(
    ShaderEditorWorkspace owner,
    ShaderEditorWorkspace.Draft draft
) {
    internal const string C_AREA = "panel/rendering.shader-editor";
    private const string C_NODE_WIDTH = "editor.width";
    private const float C_DEFAULT_WIDTH = 270f;
    private const float C_MINIMUM_WIDTH = 180f;
    private const float C_MAXIMUM_WIDTH = 800f;
    private const float C_HEADER = 32f;
    private const float C_ROW = 24f;
    private const float C_RESIZE_HANDLE = 14f;

    private static readonly Vector4 EMPTY_GROUP_HEADER = new(0.16f, 0.17f, 0.2f, EditorPalette.C_OPACITY_OPAQUE);

    private Vector2 m_origin;
    private Vector2 m_size;
    private GraphNodeRecord[]? m_inspectionNodes;
    private InspectionDrawContext? m_inspection;
    private ShaderGraphSnapshot? m_snapshot;

    internal void Draw()
    {
        DrawHeader(owner, draft);
        m_origin = ImGuiApi.GetCursorScreenPosition();
        m_size = Vector2.Max(ImGuiApi.GetContentRegionAvailable(), Vector2.One);
        RefreshPorts();
        RefreshGeometry();
        owner.RefreshCompilation(draft);
        if (draft.frameRequested)
        {
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
            Frame();
            draft.frameRequested = false;
        }

        ImGuiApi.SetNextItemAllowOverlap();
        _ = ImGuiApi.InvisibleButton(
            "##shader-canvas",
            m_size,
            (ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonMiddle | ImGuiButtonFlags.MouseButtonRight)
        );
        bool hovered = ImGuiApi.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        Vector2 mouse = ImGuiApi.GetMousePos();
        bool miniMapHovered = MiniMapContains(mouse);
        if (hovered && !miniMapHovered && ImGuiApi.IsMouseClicked(ImGuiMouseButton.Right))
        {
            EditorUI.current.widgets.CommitEdits();
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
            draft.menuPosition = ToGraph(mouse);
            draft.createFromPort = null;
            ShaderGraphGroup? hitGroup = HitGroupHeader(mouse);
            if (hitGroup is ShaderGraphGroup group)
            {
                draft.selectedGroupID = group.id;
                canvas.SelectNodes(group.nodes.Select(static id => new GraphNodeID(id)));
            }

            GraphNodeRecord? hit = hitGroup is null ? HitNode(mouse) : null;
            draft.selectedEdge = hit is null ? HitEdge(mouse) : null;
            if (draft.selectedEdge is not null)
            {
                canvas.ClearSelection();
            }
            if (hit is not null && !canvas.selectedNodes.Contains(hit.id))
            {
                canvas.SelectNodes([hit.id]);
            }
            SetStage(hit);
        }

        if (owner.assets.TryGetFileSystemEntry(draft.source.path, out AssetFileEntry entry))
        {
            EditorInteraction interaction = owner.interactions.For(C_AREA, entry);
            if (ImGuiApi.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            {
                interaction.Focus();
            }
            _ = EditorUI.current.menus.ContextMenu("##shader-menu", interaction);
        }

        Navigate(hovered && !miniMapHovered);
        EditorDrawList draw = ImGuiApi.GetDrawList();
        draw.PushClip(m_origin, m_origin + m_size, true);
        try
        {
            draw.FilledRectangle(m_origin, m_origin + m_size, Color(0.065f, 0.071f, 0.083f), 0, false);
            Grid(draw);
            Groups(draw);
            Edges(draw);
            foreach (GraphNodeRecord node in controller.document.nodes)
            {
                Node(draw, node, mouse);
            }
            Pointer(hovered && !miniMapHovered);
            if (draft.pointer.isBoxSelecting)
            {
                Vector2 min = Vector2.Min(draft.pointer.boxStart, mouse);
                Vector2 max = Vector2.Max(draft.pointer.boxStart, mouse);
                draw.FilledRectangle(min, max, Color(0.52f, 0.37f, 0.78f, EditorPalette.C_OPACITY_SUBTLE), 0, false);
                draw.Rectangle(min, max, Color(0.65f, 0.47f, 0.88f), 0, 1f);
            }

            string status = draft.source.readOnly
                            ? "Read-only · copy to project to edit"
                            : controller.isDirty ? "Unsaved changes · Save to apply" : draft.source.status;
            status += " · Saved asset: " + draft.compilationStatus;
            {
                draw.Text(m_origin + new Vector2(12, 10), ImGuiApi.GetStyleColor(ImGuiCol.TextDisabled), status, 1f);
            }

            if (draft.compilationDiagnostics.Length != 0 && mouse.Y < m_origin.Y + 32 && hovered)
            {
                EditorUI.current.widgets.DrawTooltip(draft.compilationDiagnostics);
            }
            if (draft.source.error.Length != 0)
            {
                draw.Text(m_origin + new Vector2(12, 34), Color(1f, 0.47f, 0.44f), draft.source.error, 1f);
            }
        }
        finally
        {
            draw.PopClip();
        }

        DrawMiniMap();
        // Re-submit the canvas footprint after absolutely positioned node controls. A cursor
        // move alone can exceed ImGui's pixel-rounded item bounds at fractional UI scales.
        ImGuiApi.SetCursorScreenPosition(m_origin);
        ImGuiApi.Dummy(m_size);
        SynchronizeInspection();
        EditorUI.current.widgets.CompletePropertyEdit(GesturePath());
    }

    internal void DrawInspector(
        InspectionDrawContext inspection,
        IReadOnlyList<GraphNodeID> selected
    ) {
        m_inspection = inspection;
        try
        {
            DrawInspectorContents(selected);
        }
        finally
        {
            EditorUI.current.widgets.CompletePropertyEdit(GesturePath());
            m_inspection = null;
        }
    }

    internal string Title(GraphNodeRecord node)
    {
        if (owner.drawers?.GetDisplayName(node.definitionID) is { } displayName)
        {
            return displayName;
        }
        if (node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID)
        {
            return Read(node, "settings", new ShaderGraphStageSettings()).stage + " Output";
        }
        if (node.definitionID == "inno.shader.binary")
        {
            return EditorDisplayNames.Nicify(Read(node, "operation", "add").Replace('-', ' '));
        }
        if (node.definitionID == "inno.shader.stage-input")
        {
            ShaderGraphInputSettings input = Read(node, "settings", new ShaderGraphInputSettings());
            return input.id.Length != 0 ? EditorDisplayNames.Nicify(input.id) : "Stage Input";
        }

        if (node.definitionID == "inno.shader.source")
        {
            string function = Read(node, "function", string.Empty);
            return function.Length == 0 ? "Source Function" : function;
        }

        if (node.definitionID == ShaderGraphNodes.C_CALL_DEFINITION_ID)
        {
            return Read(node, ShaderGraphNodes.C_INTERFACE_KEY, new ShaderGraphNodeInterface()).displayName;
        }
        if (node.definitionID == ShaderGraphNodes.C_INPUT_DEFINITION_ID)
        {
            return ShaderGraphNodes.ReadSettings(
                controller.document,
                owner.serialization,
                owner.context
            ).kind == ShaderGraphNodeKind.DomainOutput ? "Domain Inputs" : "Function Inputs";
        }
        if (node.definitionID == ShaderGraphNodes.C_OUTPUT_DEFINITION_ID)
        {
            return "Function Outputs";
        }
        return EditorDisplayNames.Nicify(
            node.definitionID.Replace("inno.shader.", string.Empty, StringComparison.Ordinal).Replace('-', ' ')
        );
    }

    internal static void DrawHeader(
        ShaderEditorWorkspace owner,
        ShaderEditorWorkspace.Draft? draft
    ) {
        ArgumentNullException.ThrowIfNull(owner);
        EditorUI.current.widgets.HeaderSurface("##shader-header", () =>
        {
            ImGuiApi.SetNextItemWidth(-1f);
            string suffix = draft is not null && owner.documents.Read(draft.source).isDirty ? " *" : string.Empty;
            string title = draft is null ? "Select Shader" : Path.GetFileName(draft.source.path.localPath) + suffix;
            if (EditorUI.current.widgets.BeginBoundedCombo("##shader-header-select", title))
            {
                try
                {
                    foreach (AssetFileEntry candidate in owner.assets
                        .GetFileSystemEntries(includeDirectories: false)
                        .Where(static candidate => candidate.extension.Equals(".ishader", StringComparison.OrdinalIgnoreCase))
                        .OrderBy(static candidate => candidate.assetPath.ToString(), StringComparer.Ordinal)
                    ) {
                        bool selected = draft is not null && candidate.assetPath == draft.source.path;
                        if (ImGuiApi.Selectable(candidate.assetPath.ToString(), selected))
                        {
                            if (owner.interactions.For("editor/global", candidate).Select())
                            {
                                _ = owner.Open(candidate);
                            }
                        }

                        if (selected)
                        {
                            ImGuiApi.SetItemDefaultFocus();
                        }
                    }
                }
                finally
                {
                    EditorUI.current.widgets.EndBoundedCombo();
                }
            }

            bool noDocument = draft is null;
            ImGuiApi.BeginDisabled(noDocument || draft!.source.readOnly);
            if (ImGuiApi.Button("Save")
                && draft is not null
                && owner.assets.TryGetFileSystemEntry(draft.source.path, out AssetFileEntry entry)
            ) {
                _ = owner.interactions.For(C_AREA, entry).Execute("shader/save");
            }
            EditorUI.current.widgets.DrawItemTooltip(
                "Save this shader and apply its changes (Command/Ctrl + S). Invalid graphs can be saved; rendering retains the last successful programs."
            );
            ImGuiApi.SameLine(0f, -1f);
            if (ImGuiApi.Button("Revert") && draft is not null)
            {
                EditorActionRequest request = owner.interactions.CreateRequest(
                    EditorDocumentActionIDs.C_REVERT,
                    new[] { draft.source.documentID }
                );
                _ = owner.interactions.Execute(request);
            }
            EditorUI.current.widgets.DrawItemTooltip("Restore the saved shader. This draft change can be undone.");
            ImGuiApi.EndDisabled();
            ImGuiApi.SameLine(0f, -1f);
            ImGuiApi.BeginDisabled(noDocument);
            if (ImGuiApi.Button("Format")
                && draft is not null
                && owner.assets.TryGetFileSystemEntry(draft.source.path, out AssetFileEntry formatEntry)
            ) {
                EditorUI.current.widgets.CommitEdits();
                owner.CompleteCanvasEdit(draft);
                _ = owner.interactions.For(C_AREA, formatEntry).Execute(ShaderActionIDs.C_FORMAT, owner.CaptureSelection(draft));
            }
            EditorUI.current.widgets.DrawItemTooltip(
                "Arrange the graph from inputs on the left to outputs on the right. This changes only authoring positions and is undoable."
            );
            ImGuiApi.SameLine(0f, -1f);
            if (ImGuiApi.Button("Check")
                && draft is not null
                && owner.assets.TryGetFileSystemEntry(draft.source.path, out AssetFileEntry checkEntry)
            ) {
                _ = owner.interactions.For(C_AREA, checkEntry).Execute("shader/check");
            }
            EditorUI.current.widgets.DrawItemTooltip(
                "Compile-check the current draft without saving or publishing it, and show diagnostics with source locations."
            );
            ImGuiApi.EndDisabled();
        }, spanWindowPadding: true);
    }

    private ShaderGraphSnapshot controller => m_snapshot ??= owner.documents.Read(draft.source);
    private GraphCanvasState canvas => draft.canvas;
    private GraphCanvasView view => new(canvas, m_origin, m_size);

    private void SynchronizeInspection()
    {
        if (canvas.selectedNodes.SequenceEqual(draft.inspectedNodes))
        {
            return;
        }
        draft.inspectedNodes = canvas.selectedNodes.ToArray();
        draft.inspectionSelection = new ShaderInspectionSelection(draft.source.id, draft.inspectedNodes);
        _ = owner.interactions.For("editor/global", draft.inspectionSelection).Select();
    }

    private void DrawInspectorContents(IReadOnlyList<GraphNodeID> selected)
    {
        RefreshPorts();
        bool graphNode = ShaderGraphNodes.IsNodeGraph(controller.document);
        if (!graphNode)
        {
            if (EditorUI.current.widgets.SectionHeader(
                "Preview",
                "The preview uses the current draft without publishing it to Scene or Game views."
            )) {
                EditorShaderDraftCompilationSnapshot? preview = owner.Preview(draft);
                if (preview is null)
                {
                    EditorUI.current.widgets.Hint("Run Check to build a preview for the current draft.");
                }
                else if (preview.state == EditorShaderCompilationState.Failed)
                {
                    EditorUI.current.widgets.Hint("Shader check failed. See Console.");
                }
                else if (preview.state == EditorShaderCompilationState.Succeeded
                         && preview.artifact is not null
                         && owner.interactions.TryGetModule<ShaderPreviews>(out ShaderPreviews? images)
                         && images is not null
                ) {
                    ShaderAsset shader = owner.assets.Load<ShaderAsset>(draft.source.path);
                    images.Draw(
                        draft.source.id,
                        new MaterialAsset { shader = shader },
                        preview,
                        MathF.Max(1f, MathF.Min(256f, ImGuiApi.GetContentRegionAvailable().X))
                    );
                }
            }
        }
        else
        {
            if (EditorUI.current.widgets.SectionHeader(
                "Graph Node",
                "Function Inputs and Function Outputs independently define the reusable typed interface. Check validates the interface; callers validate the inlined computation."
            )) {
                try
                {
                    ShaderGraphNodeInterface nodeInterface = ShaderGraphNodes.ReadInterface(
                        controller.document,
                        owner.serialization,
                        owner.context
                    );
                    InspectorRow(
                        "graph-node.summary",
                        "Interface",
                        () => EditorUI.current.widgets.WrappedText(
                            $"{nodeInterface.inputs.Length} input(s) · {nodeInterface.outputs.Length} output(s) · {nodeInterface.kind}"
                        )
                    );
                }
                catch (Exception failure) when (failure is InvalidOperationException
                                                or ArgumentException
                                                or FormatException
                                                or NotSupportedException)
                {
                    EditorUI.current.widgets.Hint(failure.Message);
                }
            }
        }

        if (selected.Count == 0)
        {
            if (EditorUI.current.widgets.SectionHeader(
                graphNode ? "Node Definition" : "Shader",
                graphNode ? "Select Function Inputs or Function Outputs to edit this reusable node's public interface." : "Target and public interface belong to this Shader, not to any Material override."
            )) {
                if (!graphNode)
                {
                    DrawTarget();
                }
                if (controller.document.metadata.ContainsKey(ShaderGraphDocument.C_DEFINITION_KEY))
                {
                    ShaderDefinition definition = ShaderGraphDocument.ReadDefinition(
                        controller.document,
                        owner.serialization,
                        owner.context
                    );
                    foreach (ShaderPropertyDefinition property in definition.properties)
                    {
                        InspectorRow(
                            "definition." + property.id.value,
                            property.displayName,
                            () => EditorUI.current.widgets.WrappedText(property.type + " · " + property.bindingOwner)
                        );
                    }
                }

                owner.RefreshCompilation(draft);
                InspectorRow("compilation", "Compilation", () => EditorUI.current.widgets.WrappedText(draft.compilationStatus));
            }

            return;
        }

        GraphNodeRecord[] nodes = selected.Select(controller.document.FindNode).OfType<GraphNodeRecord>().ToArray();
        if (nodes.Length != selected.Count)
        {
            EditorUI.current.widgets.Hint("Some selected nodes are unavailable. Stable identities are retained.");
        }
        if (nodes.Length == 0)
        {
            return;
        }
        if (nodes.Any(node => node.definitionID != nodes[0].definitionID))
        {
            EditorUI.current.widgets.Hint("Select nodes of the same kind to edit common settings.");
            return;
        }

        m_inspectionNodes = nodes;
        ImGuiApi.PushID(draft.source.id.ToString("N"));
        ImGuiApi.PushID(nodes[0].id.value);
        ImGuiApi.BeginDisabled(draft.source.readOnly);
        try
        {
            if (EditorUI.current.widgets.SectionHeader(
                Title(nodes[0]),
                "Inputs, defaults and output configuration are edited here. Changes remain in the Shader draft until Save."
            )) {
                if (nodes.Length > 1)
                {
                    EditorUI.current.widgets.Hint("Editing " + nodes.Length + " nodes · differing values are replaced together");
                }
                Controls(nodes[0]);
            }

            ShaderNodePort[] inputs = draft.ports[nodes[0].id].Where(port => port.direction == GraphPortDirection.Input).ToArray();
            if (inputs.Length != 0
                && EditorUI.current.widgets.SectionHeader(
                    "Inputs",
                    "Connected inputs show their source. Optional inputs use an automatic zero; required inputs must be connected in the graph."
                )
            ) {
                foreach (ShaderNodePort port in inputs)
                {
                    DrawInputDefault(nodes[0], port);
                }
            }
        }
        finally
        {
            ImGuiApi.EndDisabled();
            ImGuiApi.PopID();
            ImGuiApi.PopID();
            m_inspectionNodes = null;
        }
    }

    private void RefreshPorts()
    {
        if (draft.portRevision == controller.revision
            && draft.assetRevision == owner.assets.revision
            && draft.typeRevision == owner.definitions.typeVersion
        ) {
            return;
        }
        ShaderGraphInspection inspection = owner.documents.Inspect(draft.source);
        draft.ports.Clear();
        foreach ((GraphNodeID id, IReadOnlyList<ShaderNodePort> ports) in inspection.ports)
        {
            draft.ports[id] = ports.ToArray();
        }
        draft.missingPorts.Clear();
        draft.missingPorts.UnionWith(inspection.missingPorts);
        draft.nodeErrors.Clear();
        foreach ((GraphNodeID id, string error) in inspection.nodeErrors)
        {
            draft.nodeErrors[id] = error;
        }
        draft.groups = owner.documents.ReadGroups(controller.document);
        draft.portRevision = controller.revision;
        draft.assetRevision = owner.assets.revision;
        draft.typeRevision = owner.definitions.typeVersion;
    }

    private void Navigate(bool hovered)
    {
        if (ImGuiApi.IsAnyPopupOpen())
        {
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
            draft.navigation.Cancel();
            return;
        }
        EditorUIInput io = ImGuiApi.GetInput();
        draft.navigation.Update(
            hovered,
            ImGuiApi.IsMouseClicked(ImGuiMouseButton.Left),
            ImGuiApi.IsMouseClicked(ImGuiMouseButton.Middle),
            ImGuiApi.IsMouseButtonDown(ImGuiMouseButton.Left),
            ImGuiApi.IsMouseButtonDown(ImGuiMouseButton.Middle),
            io.alt
        );
        if (draft.navigation.isPanning)
        {
            canvas.PanBy(io.mouseDelta.X, io.mouseDelta.Y);
            ImGuiApi.SetMouseCursor(ImGuiMouseCursor.ResizeAll);
        }

        if (hovered && io.wheel != 0)
        {
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
            Vector2 pivot = ImGuiApi.GetMousePos() - m_origin;
            canvas.ZoomAt(EditorPlanarNavigation.WheelFactor(io.wheel), pivot.X, pivot.Y);
        }

        if (hovered && !io.wantsText && ImGuiApi.IsKeyPressed(ImGuiKey.F, false))
        {
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
            Frame();
        }
        if (!io.wantsText && ImGuiApi.IsKeyPressed(ImGuiKey.Escape, false))
        {
            ShaderEditorWorkspace.CancelCanvasEdit(draft);
            draft.navigation.Cancel();
            draft.createFromPort = null;
            RefreshGeometry();
        }
    }

    private void Pointer(bool hovered)
    {
        if (ImGuiApi.IsAnyPopupOpen())
        {
            return;
        }
        if (draft.navigation.isPanning || ImGuiApi.GetInput().alt)
        {
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
            return;
        }
        if (draft.pendingMove is not null)
        {
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
            return;
        }
        Vector2 mouse = ImGuiApi.GetMousePos();
        if (draft.resizingNode is GraphNodeID resizing)
        {
            ImGuiApi.SetMouseCursor(ImGuiMouseCursor.ResizeNwse);
            if (ImGuiApi.IsMouseButtonDown(ImGuiMouseButton.Left))
            {
                draft.resizePreviewWidth = Math.Clamp(
                    draft.resizeStartWidth + (mouse.X - draft.resizePointerStart.X) / canvas.zoom,
                    C_MINIMUM_WIDTH,
                    C_MAXIMUM_WIDTH
                );
            }
            else
            {
                owner.CompleteCanvasEdit(draft);
                m_snapshot = null;
            }

            return;
        }

        GraphNodeRecord? resizeTarget = !draft.source.readOnly && hovered ? HitResizeHandle(mouse) : null;
        if (resizeTarget is not null)
        {
            ImGuiApi.SetMouseCursor(ImGuiMouseCursor.ResizeNwse);
        }
        if (hovered && ImGuiApi.IsMouseClicked(ImGuiMouseButton.Left))
        {
            if (resizeTarget is not null)
            {
                BeginCanvasEdit("Resize Shader Node");
                draft.selectedGroupID = string.Empty;
                draft.selectedEdge = null;
                canvas.SelectNodes([resizeTarget.id]);
                draft.resizingNode = resizeTarget.id;
                draft.resizeStartWidth = NodeWidth(resizeTarget, includePreview: false);
                draft.resizePreviewWidth = draft.resizeStartWidth;
                draft.resizePointerStart = mouse;
                return;
            }

            GraphNodeRecord? hitNode = HitNode(mouse);
            ShaderGraphGroup? group = hitNode is null ? HitGroupHeader(mouse) : null;
            if (group is ShaderGraphGroup selectedGroup)
            {
                draft.selectedEdge = null;
                draft.selectedGroupID = selectedGroup.id;
                canvas.SelectNodes(selectedGroup.nodes.Select(static id => new GraphNodeID(id)));
                SynchronizeInspection();
                if (!draft.source.readOnly)
                {
                    BeginCanvasEdit("Move Shader Nodes");
                    draft.pointer.BeginMove(draft.layout, canvas.selectedNodes, mouse);
                }
                return;
            }
            if (hitNode is null && HitPort(mouse) is null)
            {
                draft.selectedGroupID = string.Empty;
                draft.selectedEdge = HitEdge(mouse);
                if (draft.selectedEdge is not null)
                {
                    if (!ImGuiApi.GetInput().shift)
                    {
                        canvas.ClearSelection();
                    }
                    return;
                }
            }
        }

        GraphCanvasPointerResult intent = draft.pointer.Step(view, draft.layout, new GraphCanvasPointerInput
        {
            position = mouse,
            isHovered = hovered,
            isPressed = ImGuiApi.IsMouseClicked(ImGuiMouseButton.Left),
            isDown = ImGuiApi.IsMouseButtonDown(ImGuiMouseButton.Left),
            isReleased = ImGuiApi.IsMouseReleased(ImGuiMouseButton.Left),
            shift = ImGuiApi.GetInput().shift,
            readOnly = draft.source.readOnly
        });
        if (!draft.source.readOnly && ImGuiApi.IsMouseClicked(ImGuiMouseButton.Left)
            && canvas.pendingConnection is GraphEndpoint endpoint
            && canvas.pendingConnectionDirection is GraphPortDirection direction
        ) {
            BeginCanvasEdit("Connect Shader Nodes");
            canvas.BeginConnection(endpoint, direction);
        }
        if (intent.nodePressed is GraphNodeID pressed && controller.document.FindNode(pressed) is { } node)
        {
            draft.selectedGroupID = string.Empty;
            draft.selectedEdge = null;
            SetStage(node);
            SynchronizeInspection();
            if (!draft.source.readOnly)
            {
                BeginCanvasEdit("Move Shader Nodes");
                draft.pointer.BeginMove(draft.layout, canvas.selectedNodes, mouse);
            }
        }
        if (intent.movedNodes is { } positions)
        {
            draft.pendingMove = positions;
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
        }
        if (intent.output is GraphEndpoint output && intent.input is GraphEndpoint input)
        {
            ShaderNodePort outputPort = Port(output);
            ShaderNodePort inputPort = Port(input);
            if (outputPort.type.IsEquivalentTo(inputPort.type) || inputPort.type.id == "any")
            {
                draft.pendingLink = (output, input);
            }
        }
        if (draft.canvasGesture is not null && ImGuiApi.IsMouseReleased(ImGuiMouseButton.Left))
        {
            owner.CompleteCanvasEdit(draft);
            m_snapshot = null;
        }
        if (intent.releasedOutput is GraphEndpoint released)
        {
            draft.createFromPort = released;
            draft.menuPosition = ToGraph(mouse);
            ImGuiApi.OpenPopup("##shader-menu");
        }
    }

    private void Node(
        EditorDrawList draw,
        GraphNodeRecord node,
        Vector2 mouse
    ) {
        (Vector2 min, Vector2 max) rect = Rect(node);
        if (rect.max.X < m_origin.X || rect.min.X > m_origin.X + m_size.X || rect.max.Y < m_origin.Y || rect.min.Y > m_origin.Y + m_size.Y)
        {
            return;
        }
        float zoom = canvas.zoom;
        if (!draft.layout.TryGetNode(node.id, out GraphCanvasNode? presentation))
        {
            return;
        }
        _ = view.DrawNode(
            draw,
            presentation,
            ImGuiApi.ToPackedColor(NodeHeaderColor(node)),
            canvas.selectedNodes.Contains(node.id),
            previewPosition: draft.pointer.previewPositions.TryGetValue(node.id, out GraphPosition preview) ? preview : null
        );
        ShaderNodePort[] nodePorts = draft.ports[node.id];
        if (UsesSplitPortLayout(nodePorts))
        {
            float divider = (rect.min.X + rect.max.X) * 0.5f;
            float padding = 7f * zoom;
            draw.Line(
                new Vector2(divider, rect.min.Y + C_HEADER * zoom + padding),
                new Vector2(divider, rect.max.Y - padding),
                Color(0.62f, 0.63f, 0.69f, EditorPalette.C_OPACITY_FAINT),
                1f
            );
        }
        foreach (ShaderNodePort port in nodePorts)
        {
            var endpoint = new GraphEndpoint(node.id, new GraphPortID(port.id));
            if (!TryPortPosition(endpoint, port.direction, out Vector2 point))
            {
                continue;
            }
            if (Vector2.DistanceSquared(point, mouse) <= 64f)
            {
                bool missing = draft.missingPorts.Contains(endpoint);
                bool optional = port.direction == GraphPortDirection.Input && !port.required;
                EditorUI.current.widgets.DrawTooltip(
                    port.type.id + (missing
                    ? " · missing port; reconnect explicitly"
                    : optional ? " · optional input" : port.direction == GraphPortDirection.Input ? " · required input" : string.Empty)
                );
            }
        }

        if (!draft.source.readOnly)
        {
            bool resizeHovered = ContainsResizeHandle(rect, ImGuiApi.GetMousePos());
            uint gripColor = Color(
                0.62f,
                0.63f,
                0.69f,
                resizeHovered || draft.resizingNode == node.id ? EditorPalette.C_OPACITY_EMPHASIZED : EditorPalette.C_OPACITY_MEDIUM
            );
            const float C_INSET = 4f;
            draw.Line(
                rect.max - new Vector2(C_RESIZE_HANDLE, C_INSET) * zoom,
                rect.max - new Vector2(C_INSET, C_RESIZE_HANDLE) * zoom,
                gripColor,
                1f
            );
            draw.Line(
                rect.max - new Vector2(C_RESIZE_HANDLE * 0.62f, C_INSET) * zoom,
                rect.max - new Vector2(C_INSET, C_RESIZE_HANDLE * 0.62f) * zoom,
                gripColor,
                1f
            );
        }

        if (draft.ports[node.id].Length == 0 && node.definitionID == ShaderGraphNodes.C_INPUT_DEFINITION_ID)
        {
            draw.Text(
                rect.min + new Vector2(12, C_HEADER + 8) * zoom,
                ImGuiApi.GetStyleColor(ImGuiCol.TextDisabled),
                "No caller inputs",
                (ImGuiApi.GetFontSize() * zoom) / ImGuiApi.GetFontSize()
            );
        }

        if (draft.nodeErrors.TryGetValue(node.id, out string? error))
        {
            draw.FilledCircle(new Vector2(rect.max.X - 14 * zoom, rect.min.Y + 16 * zoom), 4 * zoom, Color(1, 0.4f, 0.35f));
            if (Contains(rect, ImGuiApi.GetMousePos()))
            {
                EditorUI.current.widgets.DrawTooltip(error);
            }
        }
    }

    private void Grid(EditorDrawList draw) => view.DrawGrid(Color(0.105f, 0.115f, 0.135f));

    private void Groups(EditorDrawList draw)
    {
        foreach (ShaderGraphGroup group in draft.groups)
        {
            if (GroupRect(group) is not { } bounds)
            {
                continue;
            }
            Vector2 min = bounds.min;
            Vector2 max = bounds.max;
            bool selected = draft.selectedGroupID == group.id;
            Vector4 headerColor = GroupHeaderColor(group);
            Vector4 bodyColor = EditorPalette.WithOpacity(headerColor, EditorPalette.C_OPACITY_SOFT);
            Vector4 borderColor = selected ? new Vector4(0.65f, 0.47f, 0.88f, EditorPalette.C_OPACITY_OPAQUE) : new Vector4(
                MathF.Min(1f, headerColor.X * 1.22f),
                MathF.Min(1f, headerColor.Y * 1.22f),
                MathF.Min(1f, headerColor.Z * 1.22f),
                EditorPalette.C_OPACITY_EMPHASIZED
            );
            float headerHeight = C_HEADER * canvas.zoom;
            draw.FilledRectangle(min, max, ImGuiApi.ToPackedColor(bodyColor), 8 * canvas.zoom, false);
            draw.FilledRectangle(min, new Vector2(max.X, min.Y + headerHeight), ImGuiApi.ToPackedColor(headerColor), 8 * canvas.zoom, true);
            draw.Line(
                new Vector2(min.X, min.Y + headerHeight),
                new Vector2(max.X, min.Y + headerHeight),
                ImGuiApi.ToPackedColor(borderColor),
                1f
            );
            draw.Rectangle(min, max, ImGuiApi.ToPackedColor(borderColor), 8 * canvas.zoom, selected ? 2f : 1f);
            {
                draw.Text(
                    min + new Vector2(12, 7) * canvas.zoom,
                    ImGuiApi.GetStyleColor(ImGuiCol.Text),
                    group.title,
                    (ImGuiApi.GetFontSize() * canvas.zoom) / ImGuiApi.GetFontSize()
                );
            }
        }
    }

    private ShaderGraphGroup? HitGroupHeader(Vector2 point)
    {
        foreach (ShaderGraphGroup group in draft.groups.Reverse())
        {
            if (GroupRect(group) is { } bounds
                && point.X >= bounds.min.X
                && point.X <= bounds.max.X
                && point.Y >= bounds.min.Y
                && point.Y <= bounds.min.Y + 32f * canvas.zoom
            ) {
                return group;
            }
        }
        return null;
    }

    private (Vector2 min, Vector2 max)? GroupRect(ShaderGraphGroup group)
    {
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (string id in group.nodes)
        {
            if (controller.document.FindNode(new GraphNodeID(id)) is GraphNodeRecord node)
            {
                (Vector2 min, Vector2 max) rect = Rect(node);
                min = Vector2.Min(min, rect.min);
                max = Vector2.Max(max, rect.max);
            }
        }

        if (min.X == float.MaxValue)
        {
            return null;
        }
        return (min - new Vector2(20, 40) * canvas.zoom, max + new Vector2(20) * canvas.zoom);
    }

    private void RefreshGeometry()
    {
        bool changed = draft.layoutRevision != controller.revision
                       || draft.layoutAssetRevision != owner.assets.revision || draft.layoutTypeRevision != owner.definitions.typeVersion;
        if (!changed && draft.resizingNode is GraphNodeID resizing
            && draft.layout.TryGetNode(resizing, out GraphCanvasNode? current)
            && controller.document.FindNode(resizing) is { } resizedNode
        ) {
            if (current.size.X != NodeWidth(resizedNode))
            {
                _ = draft.layout.SetNodes(draft.layout.nodes.Select(node => node.id == resizing ? DescribeNode(resizedNode) : node));
            }
            return;
        }
        if (!changed)
        {
            return;
        }
        var nodes = new List<GraphCanvasNode>(controller.document.nodes.Count);
        foreach (GraphNodeRecord node in controller.document.nodes)
        {
            nodes.Add(DescribeNode(node));
        }
        _ = draft.layout.SetNodes(nodes);
        draft.layoutRevision = controller.revision;
        draft.layoutAssetRevision = owner.assets.revision;
        draft.layoutTypeRevision = owner.definitions.typeVersion;

        GraphCanvasNode DescribeNode(GraphNodeRecord node)
        {
            float width = NodeWidth(node);
            bool split = UsesSplitPortLayout(draft.ports[node.id]);
            int left = 0;
            int right = 0;
            List<GraphCanvasPort> ports = [];
            foreach (ShaderNodePort port in draft.ports[node.id])
            {
                bool input = port.direction == GraphPortDirection.Input;
                int row = input ? left++ : right++;
                float y = C_HEADER + C_ROW * (row + 0.5f);
                var endpoint = new GraphEndpoint(node.id, new GraphPortID(port.id));
                ports.Add(
                    new GraphCanvasPort(
                        endpoint,
                        port.direction,
                        new Vector2(input ? 0f : width, y),
                        port.id,
                        input && !port.required,
                        draft.missingPorts.Contains(endpoint),
                        (new Vector2(split && !input ? width * 0.5f : 0f, y - C_ROW * 0.5f),
                            new Vector2(split && input ? width * 0.5f : width, y + C_ROW * 0.5f))
                    )
                );
            }
            return new GraphCanvasNode(
                node.id,
                node.position,
                new Vector2(width, C_HEADER + Rows(node) * C_ROW + 20f),
                C_HEADER,
                Title(node),
                ports
            );
        }
    }

    private bool TryPortPosition(
        GraphEndpoint endpoint,
        GraphPortDirection direction,
        out Vector2 position
    ) {
        if (draft.layout.TryGetNode(endpoint.nodeID, out GraphCanvasNode? node))
        {
            foreach (GraphCanvasPort port in node.ports)
            {
                if (port.endpoint == endpoint && port.direction == direction)
                {
                    position = view.ToScreen(draft.pointer.previewPositions.GetValueOrDefault(node.id, node.position))
                               + port.position * canvas.zoom;
                    return true;
                }
            }
        }
        position = default;
        return false;
    }

    private void Edges(EditorDrawList draw)
    {
        foreach (GraphEdgeRecord edge in controller.document.edges)
        {
            if (TryPortPosition(edge.output, GraphPortDirection.Output, out Vector2 a)
                && TryPortPosition(edge.input, GraphPortDirection.Input, out Vector2 b)
            ) {
                Curve(a, b, edge.id == draft.selectedEdge);
            }
        }
        if (canvas.pendingConnection is GraphEndpoint pending
            && canvas.pendingConnectionDirection is GraphPortDirection direction
            && TryPortPosition(pending, direction, out Vector2 start)
        ) {
            if (direction == GraphPortDirection.Output)
            {
                Curve(start, ImGuiApi.GetMousePos());
            }
            else
            {
                Curve(ImGuiApi.GetMousePos(), start);
            }
        }

        void Curve(
            Vector2 a,
            Vector2 b,
            bool selected = false
        ) => view.DrawConnection(draw, a, b, selected ? Color(0.87f, 0.72f, 1f) : Color(0.59f, 0.46f, 0.82f), selected ? 3f : 2f);
    }

    private GraphEdgeID? HitEdge(Vector2 mouse)
    {
        foreach (GraphEdgeRecord edge in controller.document.edges)
        {
            if (!TryPortPosition(edge.output, GraphPortDirection.Output, out Vector2 a)
                || !TryPortPosition(edge.input, GraphPortDirection.Input, out Vector2 b)
            ) {
                continue;
            }
            if (GraphCanvasView.HitConnection(mouse, a, b))
            {
                return edge.id;
            }
        }

        return null;
    }

    private (Vector2 min, Vector2 max) Rect(GraphNodeRecord node)
    {
        if (draft.layout.TryGetNode(node.id, out GraphCanvasNode? presentation))
        {
            return view.NodeBounds(
                presentation,
                draft.pointer.previewPositions.TryGetValue(node.id, out GraphPosition preview) ? preview : null
            );
        }
        Vector2 minimum = view.ToScreen(node.position);
        return (minimum, minimum + new Vector2(NodeWidth(node), C_HEADER + Rows(node) * C_ROW + 20f) * canvas.zoom);
    }

    private int Rows(GraphNodeRecord node)
    {
        int rows = Math.Max(
            draft.ports[node.id].Count(static port => port.direction == GraphPortDirection.Input),
            draft.ports[node.id].Count(static port => port.direction == GraphPortDirection.Output)
        );
        return rows == 0 && node.definitionID is ShaderGraphNodes.C_INPUT_DEFINITION_ID or ShaderGraphNodes.C_OUTPUT_DEFINITION_ID
               ? 1
               : rows;
    }

    private GraphNodeRecord? HitNode(Vector2 point)
        => view.HitNode(draft.layout, point) is { } node ? controller.document.FindNode(node.id) : null;

    private PortHandle? HitPort(Vector2 point)
        => view.HitPort(draft.layout, point) is { } port ? new PortHandle(port.endpoint, port.direction) : null;

    private GraphNodeRecord? HitResizeHandle(Vector2 point)
    {
        foreach (GraphNodeRecord node in controller.document.nodes.Reverse())
        {
            (Vector2 min, Vector2 max) rect = Rect(node);
            if (ContainsResizeHandle(rect, point))
            {
                return node;
            }
        }

        return null;
    }

    private bool ContainsResizeHandle(
        (Vector2 min, Vector2 max) rect,
        Vector2 point
    ) {
        float extent = MathF.Max(10f, C_RESIZE_HANDLE * canvas.zoom);
        return point.X >= rect.max.X - extent && point.X <= rect.max.X + 2f && point.Y >= rect.max.Y - extent && point.Y <= rect.max.Y + 2f;
    }

    private float NodeWidth(
        GraphNodeRecord node,
        bool includePreview = true
    ) {
        if (includePreview && draft.resizingNode == node.id)
        {
            return draft.resizePreviewWidth;
        }
        float width = Read(node, C_NODE_WIDTH, C_DEFAULT_WIDTH);
        return float.IsFinite(width) ? Math.Clamp(width, C_MINIMUM_WIDTH, C_MAXIMUM_WIDTH) : C_DEFAULT_WIDTH;
    }

    private ShaderNodePort Port(PortHandle handle)
        => draft.ports[handle.endpoint.nodeID].Single(
            port => port.id == handle.endpoint.portID.value && port.direction == handle.direction
        );

    private ShaderNodePort Port(GraphEndpoint endpoint) => draft.ports[endpoint.nodeID].Single(port => port.id == endpoint.portID.value);

    private GraphPosition ToGraph(Vector2 point) => view.ToGraph(point);

    private Vector4 NodeHeaderColor(GraphNodeRecord node)
    {
        string key = node.definitionID + "/" + Title(node);
        return node.definitionID switch
        {
            ShaderGraphDocument.C_OUTPUT_DEFINITION_ID => StableHeaderColor(key, 258f, 34f),
            ShaderGraphNodes.C_OUTPUT_DEFINITION_ID => StableHeaderColor(key, 258f, 34f),
            "inno.shader.stage-input"
            or "inno.shader.constant"
            or ShaderGraphNodes.C_INPUT_DEFINITION_ID => StableHeaderColor(key, 22f, 24f),
            "inno.shader.sample" => StableHeaderColor(key, 158f, 30f),
            "inno.shader.source" => StableHeaderColor(key, 198f, 42f),
            "inno.shader.binary" => StableHeaderColor(key, 205f, 45f),
            "inno.shader.construct"
            or "inno.shader.extract"
            or "inno.shader.select"
            or "inno.shader.reroute" => StableHeaderColor(key, 178f, 58f),
            "inno.shader.storage-load"
            or "inno.shader.storage-store"
            or "inno.shader.storage-atomic-add" => StableHeaderColor(key, 105f, 42f),
            "inno.shader.discard" => StableHeaderColor(key, 350f, 22f),
            _ => StableHeaderColor(key, 0f, 360f)
        };
    }

    private Vector4 GroupHeaderColor(ShaderGraphGroup group)
    {
        Vector4 total = Vector4.Zero;
        int count = 0;
        foreach (string id in group.nodes)
        {
            if (controller.document.FindNode(new GraphNodeID(id)) is not GraphNodeRecord node)
            {
                continue;
            }
            total += NodeHeaderColor(node);
            count++;
        }

        if (count == 0)
        {
            return EMPTY_GROUP_HEADER;
        }
        Vector4 average = total / count;
        return EditorPalette.WithOpacity(average, EditorPalette.C_OPACITY_NEAR_OPAQUE);
    }

    private T Read<T>(
        GraphNodeRecord node,
        string key,
        T value
    ) => ShaderGraphDocument.Read(node, key, value, owner.serialization, owner.context);

    private void Set<T>(
        GraphNodeRecord node,
        string key,
        T value,
        bool continuous = false
    ) => SetEncoded(
        node,
        key,
        ShaderGraphDocument.Encode(value, owner.serialization, owner.context),
        continuous ? draft.valueGesture : null
    );

    private void SetValues(
        GraphNodeRecord node,
        string name,
        params (string key, GraphSerializedValue value)[] values
    ) {
        GraphDocument candidate = controller.document.Clone();
        GraphNodeRecord[] targets = m_inspectionNodes is { Length: > 1 } selected ? selected : [node];
        foreach (GraphNodeRecord target in targets)
        {
            GraphNodeRecord replacement = candidate.FindNode(target.id)!;
            foreach ((string key, GraphSerializedValue value) in values)
            {
                replacement.SetValue(key, value.Clone());
            }
        }
        Apply(candidate, name);
    }

    private void SetEncoded(
        GraphNodeRecord node,
        string key,
        GraphSerializedValue value,
        string? mergeKey
    ) {
        if (m_inspectionNodes is { Length: > 1 } selected)
        {
            GraphDocument candidate = controller.document.Clone();
            foreach (GraphNodeRecord target in selected)
            {
                if (key == "settings" && target.definitionID == "inno.shader.stage-input")
                {
                    candidate = ShaderGraphBindings.ChangeInput(
                        candidate,
                        target.id,
                        ShaderGraphDocument.Decode<ShaderGraphInputSettings>(value, owner.serialization, owner.context),
                        owner.serialization,
                        owner.context
                    );
                }
                else
                {
                    candidate.FindNode(target.id)!.SetValue(key, value.Clone());
                }
            }

            Apply(candidate, "Edit Shader Nodes", mergeKey);
        }
        else if (key == "settings" && node.definitionID == "inno.shader.stage-input")
        {
            Apply(
                ShaderGraphBindings.ChangeInput(
                    controller.document,
                    node.id,
                    ShaderGraphDocument.Decode<ShaderGraphInputSettings>(value, owner.serialization, owner.context),
                    owner.serialization,
                    owner.context
                ),
                "Edit Shader Input",
                mergeKey
            );
        }
        else
        {
            GraphDocument candidate = controller.document.Clone();
            candidate.FindNode(node.id)!.SetValue(key, value.Clone());
            Apply(candidate, "Edit Shader Node", mergeKey);
        }
    }

    private void Apply(
        GraphDocument candidate,
        string name,
        string? mergeKey = null
    ) {
        if (mergeKey is not null && EditorUI.current.widgets.editMergeKey is null)
        {
            EditorUI.current.widgets.BeginPropertyEdit(owner.interactions, GesturePath(), name);
        }
        EditorActionRequest request = owner.CreateEditRequest(draft, controller, candidate, name);
        EditorActionResult result = EditorUI.current.widgets.ExecuteEdit(owner.interactions, request);
        if (!result.succeeded)
        {
            throw new InvalidOperationException(result.message);
        }
        m_snapshot = null;
    }

    private string GesturePath() => "shader:" + draft.source.id.ToString("N") + ":" + draft.valueGesture;

    private void BeginCanvasEdit(string name)
    {
        EditorUI.current.widgets.CommitEdits();
        owner.BeginCanvasEdit(draft, name);
        m_snapshot = null;
    }

    private void SetStage(GraphNodeRecord? node)
    {
        if (node is null)
        {
            return;
        }
        string stage = node.definitionID == ShaderGraphDocument.C_OUTPUT_DEFINITION_ID ? node.id.value : Read(node, "stage", string.Empty);
        if (stage.Length != 0)
        {
            draft.activeStage = new(stage);
        }
    }

    private void Frame()
    {
        GraphNodeRecord[] selection = controller.document.nodes
            .Where(node => canvas.selectedNodes.Count == 0 || canvas.selectedNodes.Contains(node.id))
            .ToArray();
        if (selection.Length == 0)
        {
            return;
        }
        float minX = selection.Min(static node => node.position.x);
        float minY = selection.Min(static node => node.position.y);
        float maxX = selection.Max(node => node.position.x + NodeWidth(node));
        float maxY = selection.Max(node => node.position.y + C_HEADER + Rows(node) * C_ROW + 20);
        float scale = Math.Clamp(
            MathF.Min(MathF.Max(1, m_size.X - 80) / MathF.Max(1, maxX - minX), MathF.Max(1, m_size.Y - 80) / MathF.Max(1, maxY - minY)),
            0.1f,
            1f
        );
        canvas.SetViewport(new GraphPosition(m_size.X / 2 - (minX + maxX) / 2 * scale, m_size.Y / 2 - (minY + maxY) / 2 * scale), scale);
    }

    private static void InspectorRow(
        string id,
        string label,
        Action draw
    ) => EditorUI.current.widgets.PropertyRow("shader." + id, label, draw);

    private static bool UsesSplitPortLayout(IEnumerable<ShaderNodePort> ports)
        => ports.Any(static port => port.direction == GraphPortDirection.Input)
           && ports.Any(static port => port.direction == GraphPortDirection.Output);

    private static bool Contains(
        (Vector2 min, Vector2 max) rect,
        Vector2 point
    ) => point.X >= rect.min.X && point.Y >= rect.min.Y && point.X <= rect.max.X && point.Y <= rect.max.Y;

    private static uint Color(
        float r,
        float g,
        float b,
        float a = EditorPalette.C_OPACITY_OPAQUE
    ) => ImGuiApi.ToPackedColor(new Vector4(r, g, b, a));

    private static Vector4 StableHeaderColor(
        string key,
        float startHue,
        float hueRange
    ) {
        uint hash = 2_166_136_261;
        foreach (char value in key)
        {
            hash ^= value;
            hash *= 16_777_619;
        }

        float hue = (startHue + hueRange * (hash & 0xFFFF) / 65535f) % 360f;
        float saturation = 0.52f + 0.12f * ((hash >> 16) & 0xFF) / 255f;
        float brightness = 0.34f + 0.08f * ((hash >> 24) & 0xFF) / 255f;
        float chroma = brightness * saturation;
        float sector = hue / 60f;
        float secondary = chroma * (1f - MathF.Abs(sector % 2f - 1f));
        (float red, float green, float blue) = sector switch
        {
            < 1f => (chroma, secondary, 0f),
            < 2f => (secondary, chroma, 0f),
            < 3f => (0f, chroma, secondary),
            < 4f => (0f, secondary, chroma),
            < 5f => (secondary, 0f, chroma),
            _ => (chroma, 0f, secondary)
        };
        float match = brightness - chroma;
        return new(red + match, green + match, blue + match, EditorPalette.C_OPACITY_OPAQUE);
    }

    private static bool CenteredAddButton(string label)
        => EditorUI.current.widgets.CenteredButton(label, EditorUI.current.widgets.style.addButtonTopPadding);

    private readonly record struct PortHandle(
        GraphEndpoint endpoint,
        GraphPortDirection direction
    );
}
