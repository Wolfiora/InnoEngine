using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Inno.Assets.Pipeline;
using Inno.Core.Input;
using Inno.Core.Mathematics;
using Inno.Editor.Assets;
using Inno.Editor.Interactions;
using Inno.Editor.Rendering;
using Inno.Scene;

namespace Inno.Editor.Scene;

internal sealed class SceneDocumentTool(
    SceneViewport viewport,
    SceneQueries queries
) : IEditorSceneTool, IEditorSceneToolSession
{
    private const int MAX_SAMPLES = 2048;
    private const float RADIUS = 8f;

    private readonly List<Vector2> m_path = [];
    private CancellationTokenSource? m_pending;
    private EditorViewportControl? m_target;
    private Vector2 m_size;
    private Guid m_revision;
    private EditorObjectReference m_element;

    /// <inheritdoc/>
    public IEditorSceneToolSession Open(EditorSceneToolContext context) => this;

    /// <inheritdoc/>
    public IReadOnlyList<EditorSceneOverlayLine> DescribeOverlay(EditorSceneViewSample sample)
    {
        m_size = sample.size;
        if (viewport.toolID is not { } id || viewport.frame is not { } frame)
        {
            return [];
        }
        List<EditorSceneOverlayLine> lines = [];
        foreach (EditorViewportControl item in frame.tools)
        {
            if (item.id != id || item.handle is not { } point)
            {
                continue;
            }
            Vector2 center = ToScreen(point);
            var x = new Vector2(5f, 0f);
            var y = new Vector2(0f, 5f);
            lines.Add(new EditorSceneOverlayLine(center - x, center + x, Color.WHITE));
            lines.Add(new EditorSceneOverlayLine(center - y, center + y, Color.WHITE));
        }
        for (int index = 1; index < m_path.Count; index++)
        {
            lines.Add(new EditorSceneOverlayLine(m_path[index - 1], m_path[index], Color.WHITE));
        }
        return lines;
    }

    /// <inheritdoc/>
    public EditorSceneInputResult HandleInput(EditorSceneInput input)
    {
        if (m_target is null)
        {
            if (input.phase != EditorSceneInputPhase.Down || input.changedButton != MouseButton.Left
                || input.modifiers.HasFlag(KeyModifier.Alt) || viewport.toolID is null || m_size.x <= 0 || m_size.y <= 0
            ) {
                return default;
            }
            if (m_pending is not null)
            {
                return new EditorSceneInputResult(true);
            }
            if (!TryBegin(input.position, out EditorViewportControl? control) || control is null)
            {
                return default;
            }
            error = null;
            m_target = control;
            m_path.Add(input.position);
            return new EditorSceneInputResult(true, capture: true, focus: true);
        }
        if (input.phase == EditorSceneInputPhase.Move)
        {
            if (m_path.Count < MAX_SAMPLES && input.position != m_path[^1])
            {
                m_path.Add(input.position);
            }
        }
        if (input.phase == EditorSceneInputPhase.Up && input.changedButton == MouseButton.Left)
        {
            EditorViewportControl target = m_target;
            m_target = null;
            m_path.Add(input.position);
            AssetEditorPoint[] path = [.. m_path.Select(position => ToLocal(target, position))];
            m_path.Clear();
            if (path.All(static point => float.IsFinite(point.x) && float.IsFinite(point.y)))
            {
                var inputEvent = new AssetEditorInput(target.control, "commit", path[^1].x, path[^1].y) { path = path };
                m_pending = new CancellationTokenSource();
                _ = CommitAsync(target, inputEvent, m_pending.Token);
            }
            return new EditorSceneInputResult(true, release: true);
        }
        return new EditorSceneInputResult(true);
    }

    /// <inheritdoc/>
    public void Cancel(EditorSceneCancelReason reason)
    {
        m_path.Clear();
        m_target = null;
        m_pending?.Cancel();
    }

    /// <inheritdoc/>
    public void Dispose() => Cancel(EditorSceneCancelReason.ViewportClosed);

    internal string? error { get; private set; }

    internal bool hasInteraction => m_target is not null || m_pending is not null;

    private Vector2 ToScreen(Vector2 point) => new(point.x * m_size.x, point.y * m_size.y);

    private AssetEditorPoint ToLocal(
        EditorViewportControl target,
        Vector2 position
    ) {
        Vector2 local = target.origin + target.horizontal * (position.x / m_size.x) + target.vertical * (position.y / m_size.y);
        return new AssetEditorPoint(local.x, local.y);
    }

    private bool TryBegin(
        Vector2 position,
        out EditorViewportControl? control
    ) {
        control = null;
        if (viewport.frame is not { } frame || frame.sceneID != viewport.sceneID
            || viewport.host.selection.selectedTarget is not GameObject owner || owner.identity.persistentID != frame.selected
            || !viewport.host.TryGetModule(out SceneEdits? edits) || edits is null
        ) {
            return false;
        }
        foreach (EditorViewportControl item in frame.tools.Reverse())
        {
            if (item.id != viewport.toolID || string.IsNullOrWhiteSpace(item.control)
                || item.handle is { } handle && (ToScreen(handle) - position).LengthSquared() > RADIUS * RADIUS
            ) {
                continue;
            }
            GameBehavior? element = owner.GetComponents().FirstOrDefault(component => component.identity.persistentID == item.elementID);
            if (element is null)
            {
                continue;
            }
            m_element = EditorObjectReference.Capture(element);
            if (queries.FindHierarchyTarget(m_element) is not { isEditable: true } target
                || target.scene.persistentID != viewport.sceneID || !edits.HasElementEditor(target.typeID)
            ) {
                return false;
            }
            m_revision = edits.GetElementRevision(m_element);
            control = item;
            return true;
        }
        return false;
    }

    private async Task CommitAsync(
        EditorViewportControl target,
        AssetEditorInput input,
        CancellationToken cancellationToken
    ) {
        try
        {
            if (!viewport.host.TryGetModule(out SceneEdits? edits) || edits is null || m_revision != edits.GetElementRevision(m_element)
                || viewport.frame?.tools.Contains(target) != true || viewport.host.selection.selectedTarget is not GameObject owner
                || owner.identity.persistentID != viewport.frame.selected
            ) {
                throw new InvalidOperationException("The editing target changed during the gesture.");
            }
            if (target.assetID == Guid.Empty)
            {
                await edits.PresentElementAsync(m_element, input, cancellationToken);
                return;
            }
            Guid[] assets = await edits.GetElementAssetsAsync(m_element, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!assets.Contains(target.assetID) || !viewport.host.TryGetModule(out DataAssetDocuments? documents) || documents is null)
            {
                throw new InvalidOperationException("The target is no longer a referenced source.");
            }
            _ = documents.OpenEditorSource(target.assetID);
            await documents.PresentAsync(target.assetID, input, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Changing the interaction owner invalidates the pending edit.
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }
        finally
        {
            m_pending?.Dispose();
            m_pending = null;
        }
    }
}
